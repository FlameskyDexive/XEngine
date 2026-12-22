using System.Diagnostics;
using System.Text.Json;

namespace XEngine.Ai.Host;

/// <summary>Thin bridge to the editor's existing --hub-command createProject protocol.</summary>
internal static class ProjectCreationRunner
{
    public static string Create(string editorExe, string targetProjectRoot)
    {
        if (!File.Exists(editorExe))
            throw new FileNotFoundException("Editor executable not found for project creation.", editorExe);

        string target = Path.GetFullPath(targetProjectRoot);
        string? parent = Path.GetDirectoryName(target);
        string? name = Path.GetFileName(target);
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Project path must name a directory under an existing parent.", nameof(targetProjectRoot));
        Directory.CreateDirectory(parent);

        string request = JsonSerializer.Serialize(new
        {
            protocolVersion = 1,
            requestId = "xengine-cli-game-init",
            type = "createProject",
            data = new { parentFolder = parent, projectName = name },
        });
        var psi = new ProcessStartInfo
        {
            FileName = editorExe,
            Arguments = "--hub-command",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start XEngine.Editor.");
        process.StandardInput.WriteLine(request);
        process.StandardInput.Close();
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Editor project creation failed (exit {process.ExitCode}): {stderr.Trim()}".Trim());

        string? successRoot = null;
        foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                if (root.TryGetProperty("type", out JsonElement type)
                    && string.Equals(type.GetString(), "success", StringComparison.OrdinalIgnoreCase)
                    && root.TryGetProperty("data", out JsonElement data)
                    && data.TryGetProperty("projectRoot", out JsonElement projectRoot))
                    successRoot = projectRoot.GetString();
            }
            catch (JsonException)
            {
                // Ignore non-protocol diagnostics; the editor's exit code remains authoritative.
            }
        }

        string created = string.IsNullOrWhiteSpace(successRoot) ? target : Path.GetFullPath(successRoot!);
        if (!Directory.Exists(Path.Combine(created, "Assets")))
            throw new InvalidOperationException("Editor reported project creation success but Assets/ is missing.");
        return created;
    }
}
