using System.Diagnostics;
using System.Runtime.InteropServices;
using XEngine.Ai.Harness;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

internal static class ProjectCreationRunner
{
    [DllImport("libc", EntryPoint = "access")]
    private static extern int Access(string path, int mode);

    public static string Create(string editorExe, string targetProjectRoot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetProjectRoot))!);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        return CreateAsync(new EditorOptions(targetProjectRoot, Editor: editorExe), null, null, false, timeout.Token)
            .GetAwaiter().GetResult().ProjectRoot;
    }

    internal sealed record Creation(string ProjectRoot, string Status, string Name, string Editor, string? EngineVersion = null);

    internal static async Task<Creation> CreateAsync(EditorOptions options, string? key, string? intent,
        bool preview, CancellationToken ct, bool open = false)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Root));
        string name = Path.GetFileName(path);
        string? parent = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.StartsWith('.') || name.EndsWith('.') ||
            name.IndexOfAny("<>:\"/\\|?*".ToCharArray()) >= 0 || name.Any(char.IsControl) ||
            parent == null || !Directory.Exists(parent))
            throw new ArgumentException("Choose a valid project directory name under an existing parent.");
        if (key != null && (string.IsNullOrWhiteSpace(key) || key.Length > ProtocolConstants.Limits.MaxIdempotencyKeyLength))
            throw new ArgumentException("Invalid idempotency key.");
        if (new DirectoryInfo(path).LinkTarget != null) throw new ArgumentException("Creation target cannot be a link.");
        parent = EditorInstance.PhysicalPath(parent);
        string root = Path.Combine(parent, name);
        string editor = options.ResolveEditor();
        string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        string stamp = Path.Combine(root, ".xengine", "creation.json");
        string signature = Hash(JsonSerializer.Serialize(new { root, editor, intent, open, options.Graphics, options.Wait, options.Focus }));
        using var gate = preview ? null : await ProjectGate.AcquireAsync(root, "create", ct);
        if (File.Exists(stamp) && key != null)
        {
            using var saved = JsonDocument.Parse(File.ReadAllText(stamp));
            if (saved.RootElement.GetProperty("key").GetString() == Hash(key))
            {
                if (saved.RootElement.GetProperty("signature").GetString() != signature)
                    throw new EditorFailure("IDEMPOTENCY_CONFLICT", "create", "Key was already used with different arguments.");
                Validate(root);
                return saved.RootElement.GetProperty("result").Deserialize<Creation>()!;
            }
        }
        if (File.Exists(root) || Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new EditorFailure("TARGET_NOT_EMPTY", "create", "Choose an empty directory. Existing files were preserved.");
        if (!OperatingSystem.IsWindows() && Access(Directory.Exists(root) ? root : parent, 3) != 0)
            throw new EditorFailure("ACCESS_DENIED", "create", "Choose a writable directory.");
        string assembly = Path.Combine(Path.GetDirectoryName(editor)!, "XEngine.Editor.dll");
        string expected = XEngine.Editor.Projects.ProjectEngineVersion.Canonicalize(
            File.Exists(assembly) ? FileVersionInfo.GetVersionInfo(assembly).ProductVersion ?? "" : "");
        if (string.IsNullOrWhiteSpace(expected) || !Version.TryParse(expected.Split('-')[0], out _))
            throw new EditorFailure("INVALID_EDITOR", "locate", "Cannot identify the editor version. Check the XEngine installation.");
        if (preview) return new(root, "dry_run", name, editor, expected);

        string requestId = Guid.NewGuid().ToString("N");
        string request = JsonSerializer.Serialize(new
        {
            protocolVersion = 1, requestId, type = "createProject", data = new { parentFolder = parent, projectName = name }
        });
        var psi = new ProcessStartInfo(editor)
        {
            ArgumentList = { "--project-command" }, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(editor)!
        };
        using var process = Process.Start(psi) ?? throw new IOException("Cannot start editor command.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.StandardInput.WriteLineAsync(request.AsMemory(), ct);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Only the dedicated, headless creation child. Never terminate a GUI owner.
            if (!process.HasExited) process.Kill();
            throw;
        }

        string? version = null;
        string message = (await stderr).Trim();
        string step = "creating";
        foreach (string line in (await stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            using var response = JsonDocument.Parse(line);
            var frame = response.RootElement;
            if (!frame.TryGetProperty("requestId", out var id)) continue;
            if (id.GetString() != requestId || frame.GetProperty("protocolVersion").GetInt32() != 1 || version != null)
                throw new InvalidDataException("Unexpected editor command response.");
            var data = frame.GetProperty("data");
            switch (frame.GetProperty("type").GetString())
            {
                case "progress": step = data.GetProperty("stage").GetString()!; break;
                case "failure": throw new EditorFailure("CREATE_FAILED", step, data.GetProperty("message").GetString()!);
                case "success":
                    if (EditorInstance.PhysicalPath(data.GetProperty("projectRoot").GetString()!) != root)
                        throw new InvalidDataException("Editor returned a different project directory.");
                    version = data.GetProperty("engineVersion").GetString();
                    break;
            }
        }
        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(version))
            throw new EditorFailure("CREATE_FAILED", step, $"Editor exited {process.ExitCode} without confirmed success. {message}");
        if (version != expected)
            throw new EditorFailure("VERSION_MISMATCH", step, $"Expected engine {expected}, got {version}. Inspect the created project.");
        Validate(root);
        if (!HarnessInstaller.Status(root).Installed)
        {
            var result = HarnessInstaller.Install(root, options.EngineRoot);
            if (!result.Success) throw new EditorFailure("HARNESS_FAILED", "seeding", result.Error!);
        }
        var created = new Creation(root, "created", name, editor, version);
        if (key != null)
            File.WriteAllText(stamp, JsonSerializer.Serialize(new { key = Hash(key), signature, result = created }));
        return created;
    }

    private static void Validate(string root)
    {
        ProjectIdentity.RequireProject(root);
        if (!File.Exists(Path.Combine(root, "Assets", "Scenes", "SampleScene.scene")))
            throw new EditorFailure("INVALID_TEMPLATE", "seeding", "Missing standard SampleScene.");
    }
}
