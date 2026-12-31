using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Server;

/// <summary>One endpoint per leased project, one SDK session per connection. Only the tool
/// provider belongs to the collectible generation. No package delegates in session handlers.</summary>
public sealed class EditorIpcServer : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _calls = new(1);
    private readonly Func<string, string?> _control;
    private readonly AiEdition _edition;
    private readonly bool _allowEval;
    private volatile EditorInstance _state;
    private volatile Registry? _registry;
    private readonly object _audit = new();
    public MainThreadDispatcher Dispatcher { get; } = new();
    public EditorInstance State => _state;
    public int ToolCount => _registry?.Tools.Count ?? 0;
    private int _sessions;
    public int SessionCount => Volatile.Read(ref _sessions);
    public bool IsIdle => _calls.CurrentCount == 1 && Dispatcher.PendingCount == 0;

    private sealed record Registry(ServiceProvider Provider, Dictionary<string, McpServerTool> Tools,
        CancellationTokenSource Lifetime);

    public EditorIpcServer(string root, string graphics, string logPath, AiEdition edition,
        bool allowEval, Func<string, string?> control, string? captureBackend = null)
    {
        _control = control;
        _edition = edition;
        _allowEval = allowEval;
        root = EditorInstance.PhysicalPath(root);
        if (new DirectoryInfo(Path.Combine(root, "Temp")).LinkTarget != null)
            throw new IOException("Refusing a linked project Temp directory.");
        using var marker = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(root, "*.xengine").Single()));
        string version = marker.RootElement.GetProperty("version").GetString()!;
        string id = Guid.NewGuid().ToString("N");
        using var process = Process.GetCurrentProcess();
        _state = new(id, process.Id, process.StartTime.ToUniversalTime().Ticks, root,
            EditorInstance.ProjectKey(root, version), EditorInstance.Address(id),
            ProtocolConstants.CurrentVersion, graphics, logPath) { CaptureBackend = captureBackend };
        if (!OperatingSystem.IsWindows())
            Directory.CreateDirectory(Path.GetDirectoryName(_state.Endpoint)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var first = Listen();
        try { Publish(); }
        catch { first.Dispose(); throw; }
        _ = AcceptAsync(first);
    }

    public void Update(string status, string? scene, bool playing, bool dirty, bool compiling, bool importing, string? error)
    {
        var s = _state;
        if (s.Status == status && s.ScenePath == scene && s.IsPlaying == playing && s.IsDirty == dirty &&
            s.IsCompiling == compiling && s.IsImporting == importing && s.LastError == error) return;
        _state = s with { Status = status, ScenePath = scene, IsPlaying = playing, IsDirty = dirty,
            IsCompiling = compiling, IsImporting = importing, LastError = error };
        Publish();
    }

    private void Publish()
    {
        string path = EditorInstance.FilePath(_state.ProjectRoot);
        string tmp = path + "." + _state.InstanceId;
        using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(stream, _state, JsonSerializerOptions.Web);
        File.Move(tmp, path, true);
    }

    public void Mount(Assembly[] assemblies)
        => Mount(assemblies, null);

    /// <summary>Register only tools supported by the current editor host.</summary>
    public void Mount(Assembly[] assemblies, Func<string, bool>? toolFilter)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Dispatcher);
        var builder = services.AddMcpServer().WithEditionTools(typeof(AiServerHost).Assembly, _edition, toolFilter);
        foreach (var assembly in assemblies) builder.WithEditionTools(assembly, _edition, toolFilter);
        var provider = services.BuildServiceProvider();
        var tools = new Dictionary<string, McpServerTool>(StringComparer.Ordinal);
        try
        {
            foreach (var tool in provider.GetServices<McpServerTool>())
            {
                string name = tool.ProtocolTool.Name;
                if (name.StartsWith('_') || (!_allowEval && name == "runtime_eval")) continue;
                if (!tools.TryAdd(name, tool))
                    Console.Error.WriteLine($"Ignoring duplicate editor tool '{name}'.");
            }
        }
        catch { provider.Dispose(); throw; }
        _registry = new(provider, tools, new());
        _state = _state with { Generation = _state.Generation + 1 };
        Publish();
    }

    // Called once per frame before unloading. Do not block the main thread on a
    // handler which can itself be awaiting a dispatcher callback.
    private Task? _cancelGeneration;
    public bool PrepareReload()
    {
        if (_registry == null) return true;
        if (_cancelGeneration == null)
        {
            _state = _state with { Status = "reloading" };
            Publish();
            _cancelGeneration = _registry.Lifetime.CancelAsync();
            Dispatcher.CancelPending();
        }
        return _cancelGeneration.IsCompleted && _calls.CurrentCount != 0;
    }

    public void Unmount()
    {
        _state = _state with { Status = "reloading" };
        var old = Interlocked.Exchange(ref _registry, null);
        _cancelGeneration = null;
        old?.Lifetime.Cancel();
        Dispatcher.CancelPending();
        old?.Provider.Dispose();
        old?.Lifetime.Dispose();
    }

    // NamedPipeStream uses AF_UNIX on Unix. CurrentUserOnly also checks peer credentials.
    private NamedPipeServerStream Listen() => new(_state.Endpoint, PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task AcceptAsync(NamedPipeServerStream pipe)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var connected = pipe;
                pipe = Listen();
                _ = ServeAsync(connected);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Console.Error.WriteLine($"Editor IPC: {e.Message}"); }
        finally { pipe.Dispose(); }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        Interlocked.Increment(ref _sessions);
        using (pipe)
        try
        {
            var options = new McpServerOptions
            {
                ServerInfo = new() { Name = _state.InstanceId, Version = _state.ProtocolVersion },
                Handlers = new()
                {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
                    {
                        Tools = _registry?.Tools.Values.Select(t => t.ProtocolTool).ToList() ?? []
                    }),
                    CallToolHandler = CallAsync
                }
            };
            await using var server = McpServer.Create(new StreamServerTransport(pipe, pipe), options);
            await server.RunAsync(_stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { Console.Error.WriteLine($"Editor session: {e.Message}"); }
        finally { Interlocked.Decrement(ref _sessions); }
    }

    private static CallToolResult Result(object value, bool failed = false) => new()
    {
        IsError = failed,
        StructuredContent = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web),
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(value, JsonSerializerOptions.Web) }]
    };

    private async ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request, CancellationToken ct)
    {
        string name = request.Params!.Name;
        if (name == "_editor_status")
        {
            if (_state.Status == "ready")
                await Dispatcher.InvokeOnMainThreadAsync(() => _control("refresh")).WaitAsync(ct);
            return Result(_state);
        }

        int generation = _state.Generation;
        using var gate = await ProjectGate.AcquireAsync(_state.ProjectRoot, "write", ct);
        await _calls.WaitAsync(ct);
        var timer = Stopwatch.StartNew();
        bool success = false;
        try
        {
            if (JsonSerializer.SerializeToUtf8Bytes(request.Params.Arguments).Length > ProtocolConstants.Limits.MaxRequestBytes)
                return Result(new { code = "PAYLOAD_TOO_LARGE" }, true);
            if (name is "_editor_close" or "_editor_save_close" or "_editor_focus")
            {
                string? error = await Dispatcher.InvokeOnMainThreadAsync(() =>
                    ct.IsCancellationRequested ? "CANCELED" : _control(name));
                success = error == null;
                return success ? Result(new { status = "accepted" }) : Result(new { code = error }, true);
            }
            var current = _registry;
            if (current == null || current.Lifetime.IsCancellationRequested || generation != _state.Generation ||
                (_state.Status != "ready" && name != "runtime_logs"))
                return Result(new { code = "EDITOR_BUSY", phase = _state.Status }, true);
            if (!current.Tools.TryGetValue(name, out var tool))
                return Result(new { code = name == "runtime_eval" ? "EDITION_FORBIDDEN" : "TOOL_NOT_FOUND" }, true);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, current.Lifetime.Token);
            request.Services = current.Provider;
            var result = await tool.InvokeAsync(request, linked.Token);
            if (JsonSerializer.SerializeToUtf8Bytes(result).Length > ProtocolConstants.Limits.MaxResponseBytes)
                return Result(new { code = "PAYLOAD_TOO_LARGE", message = "Reduce the requested result size." }, true);
            if (result.StructuredContent is { ValueKind: JsonValueKind.Object } data &&
                data.TryGetProperty("error", out var toolError) && toolError.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(toolError.GetString()))
                return Result(new { code = "TOOL_FAILED", message = toolError.GetString(), details = data }, true);
            success = result.IsError != true;
            return result;
        }
        finally
        {
            _calls.Release();
            try
            {
                var line = JsonSerializer.Serialize(new { utc = DateTime.UtcNow, client = request.Server.ClientInfo?.Name,
                    request = request.JsonRpcRequest.Id.ToString(), tool = name, elapsedMs = timer.ElapsedMilliseconds, success });
                lock (_audit) File.AppendAllText(Path.Combine(_state.ProjectRoot, "Logs", "EditorTools.ndjson"), line + "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        Unmount();
        if (EditorInstance.Read(_state.ProjectRoot)?.InstanceId == _state.InstanceId)
            File.Delete(EditorInstance.FilePath(_state.ProjectRoot));
        if (!OperatingSystem.IsWindows())
        {
            try { Directory.Delete(Path.GetDirectoryName(_state.Endpoint)!); }
            catch (IOException) { } // outstanding clients may still be draining
        }
    }
}
