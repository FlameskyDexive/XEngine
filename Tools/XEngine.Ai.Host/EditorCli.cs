using Microsoft.Extensions.DependencyInjection;
using XEngine.Ai.Harness;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

internal static class EditorCli
{
    internal static readonly string[] Help =
    [
        "xengine create PATH [--open [--headless]] | open [PATH] [--headless | --focus] | info | status | close | restart",
        "xengine open --headless [--graphics auto|metal|vulkan|d3d11|d3d12] supports editing, play and stop without a window.",
        "Headless screenshots render a 1920x1080 PNG on demand. OpenGL requires a window and does not support headless screenshots.",
        "Omit --graphics for Metal on macOS or Vulkan on Windows and Linux. Windows also supports d3d11 and d3d12, and macOS supports Vulkan via MoltenVK.",
        "Editor launches stay in the background by default. Use --focus to bring the editor forward.",
        "xengine play | stop | logs | screenshot",
        "xengine command [NAME [JSON]] | list",
        "Uses the nearest enclosing .xengine project. Override with -p, --project or --project-path.",
        "project create PATH [--dry-run] [--idempotency-key KEY --intent TEXT] [--open]",
        "project open [PATH] [--headless | --focus] [--graphics BACKEND] [--wait started|ready] [--timeout SECONDS]",
        "project info [PATH] | project list DIR",
        "project close | editor restart [--if-dirty fail|save]",
        "editor status | editor attach | editor wait --state ready | editor refresh | editor logs | editor screenshot",
        "tool list | tool describe NAME | tool call NAME [--args JSON | --args-file PATH|-]",
        "play enter|exit | serve [--headless] [--editor-mode auto|attach|off]",
        "scene tree [PARENT] [--name TEXT] [--component TYPE] [--tag TAG] [--depth N] [--active] | scene info",
        "scene save | save-as PATH [--overwrite] | open PATH [--discard] | new [--discard]",
        "prefab create TARGET PATH | open PATH | info | save | close [--discard]",
        "object get TARGET [--component TYPE] | object duplicate TARGET [--name NAME] | object delete TARGET",
        "object create [NAME] [--shape cube|sphere|cylinder|plane] [--prefab ASSET] [--parent P] [--position x,y,z] [--components A,B]",
        "object move|rotate|scale TARGET x,y,z [--by] [--world]",
        "object rect TARGET [--position x,y] [--size w,h] [--anchor-min x,y] [--anchor-max x,y] [--pivot x,y]",
        "object set TARGET [--name N] [--enabled true|false] [--static true|false] [--tag T] [--layer L] [--parent P] [--index N]",
        "component list [TEXT] | get TARGET TYPE | add TARGET TYPE [NAME=VALUE ...] | set TARGET TYPE NAME=VALUE ... | remove TARGET TYPE",
        "view get | frame [TARGET] | set [--position x,y,z] [--look-at x,y,z] | screenshot [--width N] [--height N]",
        "undo [N] | redo [N] | undo history | batch FILE|- [--description TEXT]",
        "TARGET is an object's path (Canvas/Panel/Button), unique name or identifier. Scene edits need an open editor.",
        "cli install|status|uninstall [--engine-root DIR] [--dry-run]",
        "harness install|status|upgrade [--dry-run] | harness pack list|enable|disable PACK | health | doctor | capabilities",
        "Paths may be directories or .xengine files. Use --editor EXE or --engine-root DIR to select an installation."
    ];

    public static async Task<object> RunAsync(string[] args, EditorOptions options, IServiceProvider? services, CancellationToken ct)
    {
        string? Get(string name) => Array.IndexOf(args, name) is int i && i >= 0
            ? args.ElementAtOrDefault(i + 1) ?? throw new ArgumentException($"Missing {name} value.") : null;
        int index = HostCommandParser.CommandIndex(args);
        string action = args.ElementAtOrDefault(index + 1) ?? "";
        string root = options.Root;
        switch ((args[index], action))
        {
            case ("project", "list"):
                string under = Get("--under") ?? throw new ArgumentException("--under is required.");
                var files = Directory.EnumerateFiles(Path.GetFullPath(under), "*.xengine", new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true
                });
                var projects = new List<ProjectDescriptor>();
                foreach (string f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    try { projects.Add(ProjectIdentity.RequireProject(f)); }
                    catch (Exception ex) when (ex is ArgumentException or JsonException or IOException) { }
                }
                return projects;
            case ("project", "create"):
                if (Get("--project") == null && Get("-p") == null) throw new ArgumentException("Provide a target directory, e.g. xengine create MoonDemo.");
                bool preview = args.Contains("--dry-run");
                var creation = await ProjectCreationRunner.CreateAsync(options, Get("--idempotency-key"), Get("--intent"), preview, ct, args.Contains("--open"));
                if (!args.Contains("--open") || preview) return creation;
                try { return new { creation, open = await EditorConnection.WaitAsync(options, true, ct) }; }
                catch (Exception e)
                {
                    Environment.ExitCode = 1;
                    return new { creation, open = Failure(e, creation.ProjectRoot, "open") };
                }
            case ("project", "info"): return ProjectIdentity.RequireProject(root);
            case ("project", "open"): return await EditorConnection.WaitAsync(options, true, ct);
            case ("project", "close"): return await EditorConnection.CloseAsync(options, ct);
            case ("editor", "restart"):
                options.ResolveEditor();
                // The requested mode applies to the replacement, including a GUI to headless switch.
                var previous = await EditorConnection.CloseInstanceAsync(options with { Headless = false }, ct);
                if (previous.IsHeadless && !options.Focus && !args.Contains("--graphics"))
                    options = options with { Headless = true, Graphics = previous.CaptureBackend };
                return await EditorConnection.WaitAsync(options, true, ct);
            case ("editor", "wait"): return await EditorConnection.WaitAsync(options, false, ct);
            case ("editor", "status"):
            case ("editor", "attach"):
                var project = ProjectIdentity.RequireProject(root);
                await using (var connection = await EditorConnection.ConnectAsync(project, ct))
                {
                    if (connection == null)
                    {
                        if (action == "status" && !ProjectGate.Occupied(project.ProjectRoot))
                            return new { status = "offline", project.ProjectRoot, logPath = Path.Combine(project.ProjectRoot, "Logs", "Editor.log") };
                        throw EditorConnection.Offline(project.ProjectRoot);
                    }
                    if (action == "attach")
                    {
                        options.CheckGraphics(connection.State);
                        return new { instance = connection.State, tools = (await connection.Client.ListToolsAsync(cancellationToken: ct)).Select(t => t.Name) };
                    }
                    return connection.State;
                }
            case ("editor", "refresh"):
                return await EditorRefreshService.RefreshAsync(
                    services!.GetRequiredService<ProjectDescriptor>(), options, ct);
            case ("tool", "list" or "describe" or "call"):
            case ("editor", "logs" or "screenshot"):
            case ("play", "enter" or "exit"):
                var router = services!.GetRequiredService<ToolRouter>();
                if (action == "list") return await router.DescribeAsync(null, ct);
                string name = action switch
                {
                    "logs" or "screenshot" => "runtime_" + action,
                    "enter" or "exit" => "runtime_playmode",
                    _ => args.ElementAtOrDefault(index + 2) ?? throw new ArgumentException("Tool name required.")
                };
                if (action == "describe") return await router.DescribeAsync(name, ct);
                string? json = Get("--args");
                if (Get("--args-file") is string file)
                {
                    if (json != null) throw new ArgumentException("Use only one of --args and --args-file.");
                    json = file == "-" ? await Console.In.ReadToEndAsync(ct) : await File.ReadAllTextAsync(file, ct);
                }
                if (name == "runtime_playmode" && args[index] == "play") json = JsonSerializer.Serialize(new { action });
                if (Encoding.UTF8.GetByteCount(json ?? "") > ProtocolConstants.Limits.MaxRequestBytes)
                    throw new ArgumentException("Tool arguments exceed 1 MiB.");
                var parameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json ?? "{}")
                    ?? throw new ArgumentException("Expected a JSON object.");
                return await router.RunCliAsync(name, parameters, ct);
            default: throw new ArgumentException("Unknown subcommand. See xengine --help.");
        }
    }

    public static object Failure(Exception e, string root, string phase)
    {
        var failure = e as EditorFailure;
        root = failure?.ProjectRoot ?? root;
        string code = failure?.Code ?? (e is OperationCanceledException ? "TIMEOUT" : Program.GetErrorCode(e));
        string quoted = "'" + root.Replace("'", "'\\''") + "'";
        string next = code == "HARNESS_FAILED" ? $"harness install --project {quoted}"
            : code == "HARNESS_CONFLICT" ? $"harness upgrade --dry-run --project {quoted}"
            : code == "TARGET_NOT_EMPTY" ? $"info {quoted}"
            : phase == "create" ? $"create {quoted} --dry-run"
            : phase == "open" || code == "EDITOR_OFFLINE" ? $"open {quoted}" : $"status {quoted}";
        return new
        {
            status = "Failed",
            error = new { code, phase = failure?.Phase ?? phase, message = e.Message,
                retryable = failure?.Retryable ?? e is IOException or TimeoutException or OperationCanceledException,
                projectRoot = root, logPath = Path.Combine(root, "Logs", "Editor.log"),
                nextStep = failure?.NextStep ?? $"xengine {next}" }
        };
    }
}
