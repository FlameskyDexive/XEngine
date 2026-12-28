using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XHub.Infrastructure;

namespace XHub.Services;

/// <summary>
/// Registers the per-user <c>xengine</c> / <c>xengine-cli</c> terminal shim by delegating to the
/// selected editor installation's bundled <c>tools/xengine</c> binary. Safe and non-blocking:
/// older installs without <c>tools/xengine</c> are skipped silently.
/// </summary>
public static class CliShimService
{
    public static string? LocateCliExecutable(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)) return null;
        string root = Path.GetFullPath(installPath);
        string exe = OperatingSystem.IsWindows() ? "xengine.exe" : "xengine";
        foreach (string candidate in new[]
        {
            Path.Combine(root, "tools", exe),
            Path.Combine(root, "XEngine", "tools", exe),
        })
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Best-effort registers <paramref name="installPath"/> as the active per-user CLI target.</summary>
    public static Task<bool> RegisterAsync(string installPath, CancellationToken ct = default) =>
        Task.Run(() => Register(installPath), ct);

    public static bool Register(string installPath)
    {
        string? cli = LocateCliExecutable(installPath);
        if (cli is null) return false;
        string engineRoot = Path.GetDirectoryName(Path.GetDirectoryName(cli)!)!;
        try
        {
            var psi = new ProcessStartInfo(cli)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = engineRoot,
            };
            psi.ArgumentList.Add("cli");
            psi.ArgumentList.Add("install");
            psi.ArgumentList.Add("--engine-root");
            psi.ArgumentList.Add(engineRoot);
            using Process? proc = Process.Start(psi);
            if (proc is null) return false;
            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(); } catch { }
                return false;
            }
            if (proc.ExitCode == 0)
            {
                HubLog.Info($"Registered xengine CLI shim -> {engineRoot}");
                return true;
            }
            HubLog.Warning($"xengine cli install exited {proc.ExitCode}: {proc.StandardError.ReadToEnd()}");
            return false;
        }
        catch (Exception ex)
        {
            HubLog.Warning($"xengine cli install skipped: {ex.Message}");
            return false;
        }
    }
}
