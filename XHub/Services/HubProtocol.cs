using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace XHub.Services;

/// <summary>
/// Hub protocol constants and the <c>--hub-info</c> capability probe (§4.3). Parsing is pure
/// and unit-testable; <see cref="ProbeEditor"/> spawns the editor exe headless with a timeout.
/// </summary>
public static class HubProtocol
{
    /// <summary>The protocol version this XHub build speaks.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Generous: right after extraction a virus scanner can hold up the first start.</summary>
    private const int ProbeTimeoutMs = 60_000;

    public sealed record HubInfo(
        int ProtocolVersion,
        string EngineVersion,
        string DisplayVersion,
        string Architecture,
        string[] Capabilities);

    /// <summary>Parses stdout of <c>--hub-info</c>. Null when the payload is not hub-aware.</summary>
    public static HubInfo? ParseHubInfo(string stdout)
    {
        foreach (string rawLine in stdout.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith('{')) continue;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                if (!root.TryGetProperty("protocolVersion", out JsonElement versionEl)
                    || versionEl.ValueKind != JsonValueKind.Number)
                    continue;
                return new HubInfo(
                    versionEl.GetInt32(),
                    TryGetString(root, "engineVersion"),
                    TryGetString(root, "displayVersion"),
                    TryGetString(root, "architecture"),
                    root.TryGetProperty("capabilities", out JsonElement caps) && caps.ValueKind == JsonValueKind.Array
                        ? EnumerateStrings(caps)
                        : []);
            }
            catch (JsonException)
            {
                // not JSON — keep scanning (the editor may print unrelated lines first)
            }
        }
        return null;
    }

    /// <summary>
    /// Runs <c>&lt;editorExe&gt; --hub-info</c> and parses the reply. Null on any failure
    /// (missing exe, crash, timeout, legacy editor) — callers treat null as "no hub support".
    /// </summary>
    public static HubInfo? ProbeEditor(string editorExePath, int timeoutMs = ProbeTimeoutMs) =>
        ProbeEditor(editorExePath, out _, timeoutMs);

    /// <summary>
    /// Same probe, but <paramref name="cannotStart"/> tells an editor whose files are incomplete
    /// (the .NET host gave up before any editor code ran) from one that merely predates the protocol.
    /// </summary>
    public static HubInfo? ProbeEditor(string editorExePath, out bool cannotStart, int timeoutMs = ProbeTimeoutMs)
    {
        cannotStart = false;
        if (string.IsNullOrEmpty(editorExePath) || !File.Exists(editorExePath))
            return null;
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = editorExePath,
                    Arguments = "--hub-info",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            // A broken payload must answer with its exit code, not with a message box.
            process.StartInfo.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";
            if (!process.Start()) return null;
            // Read in the background: a blocking read would wait for the exit and defeat the timeout.
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            cannotStart = IsHostFailure(process.ExitCode);
            return stdout.Wait(timeoutMs) ? ParseHubInfo(stdout.Result) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The .NET host reports its own failures (runtime or assembly missing, unreadable config) as
    /// 0x800080xx. Other systems keep only the low byte, which is ambiguous, so they never match.
    /// </summary>
    internal static bool IsHostFailure(int exitCode) =>
        OperatingSystem.IsWindows() && ((uint)exitCode & 0xFFFFFF00) == 0x80008000;

    private static string TryGetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string[] EnumerateStrings(JsonElement array)
    {
        var values = new string[array.GetArrayLength()];
        int i = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            values[i++] = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
        }
        return values;
    }
}
