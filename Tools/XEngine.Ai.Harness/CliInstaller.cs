using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace XEngine.Ai.Harness;

/// <summary>Configuration for per-user CLI shim installation and inspection.</summary>
public sealed record CliInstallOptions(
    string? EngineRoot = null,
    string? ShimDirectory = null,
    bool ModifyUserPath = true,
    bool DryRun = false);

/// <summary>Current installation status of the per-user <c>xengine</c> / <c>xengine-cli</c> shims.</summary>
public sealed record CliInstallStatus(
    bool Installed,
    string ShimDirectory,
    string TargetFilePath,
    string? TargetEngineRoot,
    string? TargetCommand,
    IReadOnlyList<string> TargetBaseArgs,
    bool TargetExists,
    bool InUserPath,
    IReadOnlyList<string> Commands,
    string? PathHint);

/// <summary>Outcome of installing or uninstalling the per-user CLI shims.</summary>
public sealed record CliInstallResult(
    bool Success,
    string Action,
    bool DryRun,
    string ShimDirectory,
    string? TargetEngineRoot,
    string? TargetCommand,
    bool PathUpdated,
    bool InUserPath,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Warnings,
    string? PathHint,
    string? Error);

/// <summary>
/// Installs, updates, inspects, and uninstalls per-user <c>xengine</c> / <c>xengine-cli</c> command
/// shims in a stable version-independent directory (<c>%LOCALAPPDATA%\XEngine\bin</c> on Windows,
/// <c>~/.local/bin</c> on macOS/Linux). This allows game developers who only installed the Editor
/// (without engine source) to run <c>xengine</c> from any terminal without elevation and switch
/// side-by-side engine versions without mutating <c>PATH</c> repeatedly.
/// </summary>
public static class CliInstaller
{
    private const string TargetFileName = "cli-target.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record CliTargetStamp(
        string EngineRoot,
        string Command,
        string[] BaseArgs,
        DateTimeOffset UpdatedAtUtc);

    public static string DefaultShimDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "XEngine", "bin");
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "bin");
    }

    public static string ResolveTargetFilePath(string shimDirectory)
    {
        string fullShim = Path.GetFullPath(shimDirectory);
        string? parent = Path.GetDirectoryName(fullShim);
        if (OperatingSystem.IsWindows() && parent is not null)
            return Path.Combine(parent, TargetFileName);
        return Path.Combine(fullShim, "." + TargetFileName);
    }

    /// <summary>Installs or updates the <c>xengine</c> and <c>xengine-cli</c> shims for the located engine.</summary>
    public static CliInstallResult Install(CliInstallOptions? options = null)
    {
        options ??= new CliInstallOptions();
        string shimDir = Path.GetFullPath(string.IsNullOrWhiteSpace(options.ShimDirectory)
            ? DefaultShimDirectory()
            : options.ShimDirectory);
        string targetStampPath = ResolveTargetFilePath(shimDir);

        EngineLayout? layout = options.EngineRoot is not null
            ? EngineLocator.Describe(options.EngineRoot)
            : EngineLocator.Locate(AppContext.BaseDirectory);
        if (layout is null)
        {
            return new CliInstallResult(
                false, "install", options.DryRun, shimDir, null, null, false, false, [], [], null,
                "Could not locate an XEngine installation (expected shipped 'harness/skills' + 'tools/' or repo root). Pass --engine-root.");
        }

        string command = layout.Cli.Command;
        string[] baseArgs = layout.Cli.BaseArgs;
        string targetCheckPath = baseArgs.Length > 0 ? baseArgs[0] : command;
        var warnings = new List<string>();
        if (!File.Exists(targetCheckPath))
            warnings.Add($"Target CLI file does not exist yet at '{targetCheckPath}'; shim still written.");

        (string xengineShim, string cliShim) = ShimFilePaths(shimDir);
        string[] files = [xengineShim, cliShim, targetStampPath];

        bool alreadyInPath = IsInUserPath(shimDir);
        bool pathUpdated = false;
        string? pathHint = null;

        if (!options.DryRun)
        {
            Directory.CreateDirectory(shimDir);
            Directory.CreateDirectory(Path.GetDirectoryName(targetStampPath)!);

            if (OperatingSystem.IsWindows())
            {
                string content = BuildWindowsCmdShim(command, baseArgs);
                File.WriteAllText(xengineShim, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.WriteAllText(cliShim, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (options.ModifyUserPath && !alreadyInPath)
                {
                    pathUpdated = TryAddToWindowsUserPath(shimDir, warnings);
                    alreadyInPath = alreadyInPath || pathUpdated;
                }
            }
            else
            {
                string content = BuildPosixShellShim(command, baseArgs);
                WriteExecutablePosixScript(xengineShim, content);
                WriteExecutablePosixScript(cliShim, content);
                if (!alreadyInPath)
                    pathHint = $"Add '{shimDir}' to PATH in your shell profile (e.g. export PATH=\"{shimDir}:$PATH\").";
            }

            var stamp = new CliTargetStamp(layout.EngineRoot, command, baseArgs, DateTimeOffset.UtcNow);
            File.WriteAllText(targetStampPath, JsonSerializer.Serialize(stamp, JsonOptions));
        }
        else if (!alreadyInPath)
        {
            pathHint = OperatingSystem.IsWindows()
                ? $"Would add '{shimDir}' to user PATH."
                : $"Add '{shimDir}' to PATH in your shell profile (e.g. export PATH=\"{shimDir}:$PATH\").";
        }

        return new CliInstallResult(
            true,
            "install",
            options.DryRun,
            shimDir,
            layout.EngineRoot,
            command,
            pathUpdated,
            alreadyInPath,
            files,
            warnings,
            pathHint,
            null);
    }

    /// <summary>Inspects the current per-user CLI shim installation.</summary>
    public static CliInstallStatus Status(CliInstallOptions? options = null)
    {
        options ??= new CliInstallOptions();
        string shimDir = Path.GetFullPath(string.IsNullOrWhiteSpace(options.ShimDirectory)
            ? DefaultShimDirectory()
            : options.ShimDirectory);
        string targetStampPath = ResolveTargetFilePath(shimDir);
        (string xengineShim, string cliShim) = ShimFilePaths(shimDir);

        var present = new List<string>();
        if (File.Exists(xengineShim)) present.Add(Path.GetFileName(xengineShim));
        if (File.Exists(cliShim)) present.Add(Path.GetFileName(cliShim));

        CliTargetStamp? stamp = ReadStamp(targetStampPath);
        string? targetCheck = stamp is null ? null : (stamp.BaseArgs.Length > 0 ? stamp.BaseArgs[0] : stamp.Command);
        bool targetExists = targetCheck is not null && File.Exists(targetCheck);
        bool inPath = IsInUserPath(shimDir);
        string? pathHint = inPath ? null : (OperatingSystem.IsWindows()
            ? $"Run 'xengine cli install' to register '{shimDir}' in user PATH."
            : $"Add '{shimDir}' to PATH (export PATH=\"{shimDir}:$PATH\").");

        return new CliInstallStatus(
            Installed: present.Count == 2 && stamp is not null,
            ShimDirectory: shimDir,
            TargetFilePath: targetStampPath,
            TargetEngineRoot: stamp?.EngineRoot,
            TargetCommand: stamp?.Command,
            TargetBaseArgs: stamp?.BaseArgs ?? [],
            TargetExists: targetExists,
            InUserPath: inPath,
            Commands: present,
            PathHint: pathHint);
    }

    /// <summary>Removes the per-user <c>xengine</c> / <c>xengine-cli</c> shims and optional PATH entry.</summary>
    public static CliInstallResult Uninstall(CliInstallOptions? options = null)
    {
        options ??= new CliInstallOptions();
        string shimDir = Path.GetFullPath(string.IsNullOrWhiteSpace(options.ShimDirectory)
            ? DefaultShimDirectory()
            : options.ShimDirectory);
        string targetStampPath = ResolveTargetFilePath(shimDir);
        (string xengineShim, string cliShim) = ShimFilePaths(shimDir);

        var removed = new List<string>();
        var warnings = new List<string>();
        foreach (string path in new[] { xengineShim, cliShim, targetStampPath })
        {
            if (!File.Exists(path)) continue;
            removed.Add(path);
            if (!options.DryRun)
                File.Delete(path);
        }

        bool pathUpdated = false;
        if (!options.DryRun && options.ModifyUserPath && OperatingSystem.IsWindows() && IsInUserPath(shimDir))
            pathUpdated = TryRemoveFromWindowsUserPath(shimDir, warnings);

        return new CliInstallResult(
            true,
            "uninstall",
            options.DryRun,
            shimDir,
            null,
            null,
            pathUpdated,
            IsInUserPath(shimDir),
            removed,
            warnings,
            null,
            null);
    }

    private static (string XengineShim, string CliShim) ShimFilePaths(string shimDir) =>
        OperatingSystem.IsWindows()
            ? (Path.Combine(shimDir, "xengine.cmd"), Path.Combine(shimDir, "xengine-cli.cmd"))
            : (Path.Combine(shimDir, "xengine"), Path.Combine(shimDir, "xengine-cli"));

    private static string BuildWindowsCmdShim(string command, string[] baseArgs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.Append('"').Append(command).Append('"');
        foreach (string arg in baseArgs)
            sb.Append(" \"").Append(arg).Append('"');
        sb.AppendLine(" %*");
        return sb.ToString();
    }

    private static string BuildPosixShellShim(string command, string[] baseArgs)
    {
        static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
        var sb = new StringBuilder();
        sb.AppendLine("#!/bin/sh");
        sb.Append("exec ").Append(Quote(command));
        foreach (string arg in baseArgs)
            sb.Append(' ').Append(Quote(arg));
        sb.AppendLine(" \"$@\"");
        return sb.ToString();
    }

    private static void WriteExecutablePosixScript(string path, string content)
    {
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static CliTargetStamp? ReadStamp(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<CliTargetStamp>(File.ReadAllText(path), JsonOptions); }
        catch { return null; }
    }

    private static bool IsInUserPath(string shimDir)
    {
        string normalized = NormalizePathSegment(shimDir);
        string? raw = OperatingSystem.IsWindows()
            ? Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User)
              + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")
            : Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(raw)) return false;

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        foreach (string entry in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(NormalizePathSegment(entry), normalized, comparison))
                return true;
        }
        return false;
    }

    private static bool TryAddToWindowsUserPath(string shimDir, List<string> warnings)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            string current = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
            List<string> parts = current
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            string normalized = NormalizePathSegment(shimDir);
            if (parts.Any(p => string.Equals(NormalizePathSegment(p), normalized, StringComparison.OrdinalIgnoreCase)))
                return false;

            parts.Add(shimDir);
            Environment.SetEnvironmentVariable("Path", string.Join(';', parts), EnvironmentVariableTarget.User);
            BroadcastEnvironmentChange();
            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not update user PATH automatically: {ex.Message}");
            return false;
        }
    }

    private static bool TryRemoveFromWindowsUserPath(string shimDir, List<string> warnings)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            string current = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
            string normalized = NormalizePathSegment(shimDir);
            List<string> parts = current
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            int removed = parts.RemoveAll(p => string.Equals(NormalizePathSegment(p), normalized, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;

            Environment.SetEnvironmentVariable("Path", string.Join(';', parts), EnvironmentVariableTarget.User);
            BroadcastEnvironmentChange();
            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not clean user PATH automatically: {ex.Message}");
            return false;
        }
    }

    private static string NormalizePathSegment(string segment)
    {
        string trimmed = segment.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        try { return Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return trimmed; }
    }

    private static void BroadcastEnvironmentChange()
    {
        if (!OperatingSystem.IsWindows()) return;
        const int HwndBroadcast = 0xffff;
        const uint WmSettingChange = 0x001a;
        const uint SmtoAbortIfHung = 0x0002;
        try
        {
            _ = SendMessageTimeout((IntPtr)HwndBroadcast, WmSettingChange, IntPtr.Zero, "Environment",
                SmtoAbortIfHung, 2000, out _);
        }
        catch { /* best-effort notification for open shells */ }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
