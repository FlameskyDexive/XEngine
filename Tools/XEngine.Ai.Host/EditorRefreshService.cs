using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>Structured outcome of <c>editor_refresh</c> / <c>asset-refresh</c>.</summary>
public sealed record EditorRefreshResult(
    bool Succeeded,
    string Mode,
    int ExitCode,
    int? AssetCount,
    string Message,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors);

/// <summary>
/// Refreshes the project's asset database: forwards <c>runtime_refresh</c> when a live editor IPC
/// instance is already open, or launches headless <c>XEngine.Editor --refresh-assets --project ...</c>
/// when offline.
/// </summary>
internal static class EditorRefreshService
{
    public static async Task<EditorRefreshResult> RefreshAsync(
        ProjectDescriptor project,
        EditorOptions options,
        CancellationToken cancellationToken)
    {
        // 1. Live editor fast path: reuse running IPC session if present.
        await using (EditorConnection? conn = await TryConnectLiveAsync(project, cancellationToken))
        {
            if (conn is not null)
            {
                var response = await conn.Client.CallToolAsync("runtime_refresh", cancellationToken: cancellationToken);
                bool ok = response.IsError != true;
                int? count = null;
                string message = "Refreshed live editor asset database.";
                if (response.StructuredContent is JsonElement el && el.ValueKind == JsonValueKind.Object)
                {
                    if (el.TryGetProperty("assetCount", out JsonElement c) && c.TryGetInt32(out int parsed))
                        count = parsed;
                    if (el.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String)
                        message = m.GetString() ?? message;
                    if (el.TryGetProperty("success", out JsonElement s) && s.ValueKind == JsonValueKind.False)
                        ok = false;
                }
                return new EditorRefreshResult(ok, "live", ok ? 0 : 1, count, message, [], ok ? [] : [message]);
            }
        }

        // 2. Headless fallback: XEngine.Editor --refresh-assets --project <root>.
        string editorExe = options.ResolveEditor();
        var psi = new ProcessStartInfo(editorExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(editorExe)!,
        };
        psi.ArgumentList.Add("--refresh-assets");
        psi.ArgumentList.Add("--project");
        psi.ArgumentList.Add(project.ProjectRoot);

        using Process proc = Process.Start(psi)
            ?? throw new IOException($"Failed to launch editor at '{editorExe}'.");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        var warnings = new List<string>();
        var errors = new List<string>();
        foreach (string line in (stdout + "\n" + stderr).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Contains("[Error]", StringComparison.OrdinalIgnoreCase) || line.Contains("ERROR:", StringComparison.Ordinal))
                errors.Add(line);
            else if (line.Contains("[Warning]", StringComparison.OrdinalIgnoreCase) || line.Contains("WARN:", StringComparison.Ordinal))
                warnings.Add(line);
        }

        bool succeeded = proc.ExitCode == 0;
        string summary = succeeded
            ? $"Headless asset refresh succeeded ({warnings.Count} warning(s))."
            : $"Headless asset refresh failed with exit code {proc.ExitCode}.";
        return new EditorRefreshResult(succeeded, "headless", proc.ExitCode, null, summary, warnings, errors);
    }

    private static async Task<EditorConnection?> TryConnectLiveAsync(ProjectDescriptor project, CancellationToken ct)
    {
        try { return await EditorConnection.ConnectAsync(project, ct); }
        catch { return null; }
    }
}
