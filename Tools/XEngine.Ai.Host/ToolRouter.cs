using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>CLI and stdio both invoke the same SDK tools. Runtime tools are fetched from
/// a verified session and only forwarded if the editor actually registered them.</summary>
internal sealed class ToolRouter(IServiceProvider services, ProjectDescriptor project, EditorOptions options)
{
    private readonly Dictionary<string, McpServerTool> _offline = services.GetKeyedServices<McpServerTool>("offline")
        .ToDictionary(t => t.ProtocolTool.Name, StringComparer.Ordinal);
    private volatile Tool[] _live = [];
    private string? _lastError;

    public async Task MonitorAsync(McpServer server, CancellationToken ct)
    {
        try
        {
            while (server.ClientInfo == null) await Task.Delay(50, ct);
            if (options.Mode == "auto")
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(options.Timeout));
                try { await EditorConnection.WaitAsync(options with { Wait = "started" }, true, deadline.Token); }
                catch (Exception ex) { _lastError = ex.Message; Console.Error.WriteLine(ex.Message); }
            }
            string? previous = null;
            while (!ct.IsCancellationRequested)
            {
                var hint = EditorInstance.Read(project.ProjectRoot);
                string? key = hint == null || !hint.IsRunning() ? null : $"{hint.InstanceId}/{hint.Generation}/{hint.Status}";
                if (previous != key)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        _live = await LiveAsync(deadline.Token);
                        if (_live.Length > 0) _lastError = null;
                        previous = key;
                        await server.SendNotificationAsync("notifications/tools/list_changed", ct);
                    }
                    catch (Exception e) { _lastError = e.Message; _live = []; }
                }
                await Task.Delay(500, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    internal static bool Callable(EditorInstance state, string name) => state.Status == "ready" || name == "runtime_logs";

    internal static async Task<Tool[]> ReadToolsAsync(EditorConnection connection, CancellationToken ct) =>
        (await connection.Client.ListToolsAsync(cancellationToken: ct)).Select(t => t.ProtocolTool).ToArray();

    private async Task<Tool[]> LiveAsync(CancellationToken ct)
    {
        if (options.Mode == "off") return [];
        await using var connection = await EditorConnection.ConnectAsync(project, ct);
        if (connection == null) return [];
        options.CheckGraphics(connection.State);
        return (await ReadToolsAsync(connection, ct)).Where(t => Callable(connection.State, t.Name) && !_offline.ContainsKey(t.Name)).ToArray();
    }

    private IEnumerable<Tool> Local => _offline.Values.Select(t => t.ProtocolTool)
        .Where(t => options.Mode != "off" || !Controls.IsControl(t.Name));

    public ValueTask<ListToolsResult> ListAsync(RequestContext<ListToolsRequestParams> request, CancellationToken ct) =>
        ValueTask.FromResult(new ListToolsResult { Tools = Local.Concat(_live).ToList() });

    public async Task<object> DescribeAsync(string? name, CancellationToken ct)
    {
        var probe = options.Mode == "off" ? new HealthService.Probe(null, []) : await HealthService.ProbeAsync(project, ct);
        if (probe.Instance != null) options.CheckGraphics(probe.Instance);
        var tools = Local.Concat(probe.Tools.Where(t => !_offline.ContainsKey(t.Name))).Where(t => name == null || t.Name == name)
            .Select(t => new { t.Name, t.Description, t.InputSchema, t.OutputSchema,
                source = _offline.ContainsKey(t.Name) ? "host" : "editor",
                version = ProtocolConstants.CurrentVersion, supported = true, registered = true,
                callable = _offline.ContainsKey(t.Name) || probe.Instance != null && Callable(probe.Instance, t.Name),
                permission = CapabilityCatalog.MetadataFor(t.Name).risk.ToString() }).ToArray();
        if (name == null) return tools;
        return tools.FirstOrDefault() ?? throw Missing(name);
    }

    private static EditorFailure Missing(string name) => name is "code_symbols" or "run_tests"
        ? new("EDITION_FORBIDDEN", "authorize", "This tool is restricted to the engine-dev edition.")
        : name == "runtime_eval"
        ? new("EDITION_FORBIDDEN", "authorize", "runtime_eval requires explicit --allow-eval on the editor.")
        : new("TOOL_NOT_FOUND", "dispatch", $"Tool '{name}' is not registered. Check tool list and installed packages.");

    public async Task<object> RunCliAsync(string name, Dictionary<string, JsonElement> args, CancellationToken ct)
    {
        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), new(), serviceProvider: services);
        var context = new RequestContext<CallToolRequestParams>(server, new JsonRpcRequest
        {
            Method = "tools/call", Id = new(Guid.NewGuid().ToString("N"))
        }, new() { Name = name, Arguments = args }) { Services = services };
        var result = await DispatchAsync(context, ct);
        if (result.IsError == true)
            throw new EditorFailure(result.StructuredContent?.TryGetProperty("code", out var code) == true ? code.GetString()! : "TOOL_FAILED",
                "call", result.StructuredContent?.TryGetProperty("message", out var message) == true ? message.GetString() ?? name :
                    result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? name);
        if (result.StructuredContent is { } data) return data;
        if (result.Content is [TextContentBlock text])
        {
            try { return JsonSerializer.Deserialize<JsonElement>(text.Text); }
            catch (JsonException) { return text.Text; }
        }
        return result.Content;
    }

    public async ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.Timeout));
        try { return await DispatchAsync(request, deadline.Token); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var error = JsonSerializer.SerializeToElement(EditorCli.Failure(e, project.ProjectRoot, "call"), JsonOutput.Options);
            return new() { IsError = true, StructuredContent = error, Content = [new TextContentBlock { Text = error.ToString() }] };
        }
    }

    private async Task<CallToolResult> DispatchAsync(RequestContext<CallToolRequestParams> request, CancellationToken ct)
    {
        var p = request.Params!;
        string name = p.Name;
        if (name == "tool_call" && options.Mode != "off")
        {
            Validate(_offline[name].ProtocolTool, p);
            var values = p.Arguments ?? throw new ArgumentException("Missing tool name.");
            name = values["name"].GetString()!;
            if (name == "tool_call") throw new ArgumentException("Recursive tool_call.");
            p = new() { Name = name, Meta = p.Meta, Arguments = values.TryGetValue("args", out var args)
                ? args.Deserialize<Dictionary<string, JsonElement>>() : new Dictionary<string, JsonElement>() };
            request = new(request.Server, request.JsonRpcRequest, p) { Services = services };
        }
        if (JsonSerializer.SerializeToUtf8Bytes(p.Arguments).Length > ProtocolConstants.Limits.MaxRequestBytes)
            throw new ArgumentException("Tool arguments exceed 1 MiB.");
        if (_offline.TryGetValue(name, out var tool))
        {
            if (options.Mode == "off" && Controls.IsControl(name)) throw Missing(name);
            Validate(tool.ProtocolTool, p);
            using var gate = Controls.IsControl(name) ? null : await GuardWriteAsync(project, name, ct);
            return await tool.InvokeAsync(request, ct);
        }
        if (options.Mode == "off" || name.StartsWith('_')) throw Missing(name);
        await using var connection = await EditorConnection.ConnectAsync(project, ct);
        if (connection == null)
            throw name.StartsWith("runtime_") ? EditorConnection.Offline(project.ProjectRoot) : Missing(name);
        options.CheckGraphics(connection.State);
        var live = (await ReadToolsAsync(connection, ct)).SingleOrDefault(t => t.Name == name) ?? throw Missing(name);
        Validate(live, p);
        await using var progress = connection.Client.RegisterNotificationHandler("notifications/progress", async (notification, token) =>
        {
            if (p.ProgressToken != null && notification.Params?.Deserialize<ProgressNotificationParams>() is { } update)
                await request.Server.NotifyProgressAsync(update, token);
        });
        try { return await connection.Client.CallToolAsync(p, ct); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            throw new EditorFailure("OUTCOME_UNKNOWN", "call", "Connection lost after dispatch. Check editor state and journal before retrying.");
        }
    }

    private static void Validate(Tool tool, CallToolRequestParams p)
    {
        if (tool.InputSchema.TryGetProperty("required", out var required))
            foreach (var key in required.EnumerateArray())
                if (p.Arguments?.ContainsKey(key.GetString()!) != true)
                    throw new ArgumentException($"Missing required argument '{key}'.");
        if (p.Arguments != null && tool.InputSchema.TryGetProperty("properties", out var properties))
            foreach (var key in p.Arguments.Keys)
                if (!properties.TryGetProperty(key, out _)) throw new ArgumentException($"Unknown argument '{key}'.");
    }

    internal static async Task<IDisposable?> GuardWriteAsync(ProjectDescriptor project, string name, CancellationToken ct)
    {
        if (name is "workflow_run" or "workflow_list") return null; // each workflow step takes its own gate
        if (name is "build_project" or "game_capture" or "game_verify" && ProjectGate.Occupied(project.ProjectRoot))
            throw new EditorFailure("PROJECT_BUSY", "build", "Save and close the editor before an exclusive build.");
        if (CapabilityCatalog.MetadataFor(name).risk == RiskLevel.ReadOnly) return null;
        var gate = await ProjectGate.AcquireAsync(project.ProjectRoot, "write", ct);
        try
        {
            if (ProjectGate.Occupied(project.ProjectRoot))
            {
                await using var connection = await EditorConnection.ConnectAsync(project, ct) ?? throw EditorConnection.Offline(project.ProjectRoot);
                if (connection.State.IsDirty) throw new EditorFailure("EDITOR_DIRTY", "write",
                    $"Save '{connection.State.ScenePath ?? "the active scene"}' before writing project files.");
            }
            return gate;
        }
        catch { gate.Dispose(); throw; }
    }

    [McpServerToolType]
    internal static class Controls
    {
        internal static bool IsControl(string name) => name is "editor_status" or "editor_wait" or "project_open" or "project_close" or "tool_list" or "tool_call";

        [McpServerTool(Name = "editor_status"), Description("Probe this project's editor without starting it.")]
        public static async Task<object> Status(IServiceProvider sp, CancellationToken ct)
        {
            await using var connection = await EditorConnection.ConnectAsync(sp.GetRequiredService<ProjectDescriptor>(), ct);
            return (object?)connection?.State ?? new { status = "offline", lastError = sp.GetRequiredService<ToolRouter>()._lastError };
        }

        [McpServerTool(Name = "editor_wait"), Description("Wait for this project's editor to become ready.")]
        public static Task<EditorInstance> Wait(IServiceProvider sp, CancellationToken ct) =>
            EditorConnection.WaitAsync(sp.GetRequiredService<EditorOptions>(), false, ct);

        [McpServerTool(Name = "project_open"), Description("Open or reuse this project's editor. The editor stays in the background by default.")]
        public static Task<EditorInstance> Open(IServiceProvider sp, CancellationToken ct) =>
            EditorConnection.WaitAsync(sp.GetRequiredService<EditorOptions>(), true, ct);

        [McpServerTool(Name = "project_close"), Description("Close this project's editor, refusing unsaved changes.")]
        public static Task<object> Close(IServiceProvider sp, CancellationToken ct) =>
            EditorConnection.CloseAsync(sp.GetRequiredService<EditorOptions>(), ct);

        [McpServerTool(Name = "tool_list"), Description("Refresh available tools including editor package tools.")]
        public static Task<object> List(IServiceProvider sp, CancellationToken ct) =>
            sp.GetRequiredService<ToolRouter>().DescribeAsync(null, ct);

        [McpServerTool(Name = "tool_call"), Description("Invoke a registered tool by name with a JSON object.")]
        public static object Call(string name, Dictionary<string, JsonElement>? args = null) =>
            throw new InvalidOperationException("Dispatched by ToolRouter.");
    }
}
