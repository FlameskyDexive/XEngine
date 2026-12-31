using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using XEngine.Ai.Harness;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

internal sealed class EditorFailure(string code, string phase, string message, bool retryable = false,
    string? nextStep = null, string? projectRoot = null)
    : Exception(message)
{
    public string Code => code;
    public string Phase => phase;
    public bool Retryable => retryable;
    public string? NextStep => nextStep;
    public string? ProjectRoot => projectRoot;
}

internal sealed record EditorOptions(string Root, string? Editor = null, string? EngineRoot = null,
    string? Graphics = null, string Wait = "ready", int Timeout = 120, bool Focus = false,
    string Mode = "attach", string IfDirty = "fail", bool Headless = false)
{
    public string ResolveEditor()
    {
        string? path = Editor == null ? EngineLocator.FindEditor(EngineRoot) : Path.GetFullPath(Editor);
        if (path == null || !File.Exists(path) || (!OperatingSystem.IsWindows() &&
            (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0))
            throw new EditorFailure("EDITOR_NOT_FOUND", "locate", "Pass --editor <XEngine.Editor executable> or --engine-root.");
        return path;
    }

    public void CheckGraphics(EditorInstance state)
    {
        if ((Headless && !state.IsHeadless) || (Focus && state.IsHeadless))
            throw new EditorFailure("EDITOR_MODE_MISMATCH", state.Status,
                "The open editor uses a different mode. Save changes and close it before switching modes.");
        string? selected = Headless ? state.CaptureBackend : state.GraphicsBackend;
        if (Graphics != null && !string.Equals(Graphics, selected, StringComparison.OrdinalIgnoreCase))
            throw new EditorFailure("GRAPHICS_MISMATCH", state.Status,
                $"Running {selected ?? state.GraphicsBackend}. Use xengine restart {(Headless ? "--headless " : "")}--graphics {Graphics}.");
    }

    public static EditorOptions Parse(string root, string[] args, bool serve)
    {
        string? Get(string option)
        {
            int i = Array.IndexOf(args, option);
            if (i < 0) return null;
            if (i + 1 == args.Length || args[i + 1].StartsWith("--")) throw new ArgumentException($"Missing {option} value.");
            return args[i + 1];
        }
        string wait = Get("--wait") ?? Get("--state") ?? "ready";
        bool headless = args.Contains("--headless");
        string mode = Get("--editor-mode") ?? (serve ? (headless ? "auto" : "off") : "attach");
        if (headless && (args.Contains("--focus") || mode == "off"))
            throw new ArgumentException("--headless cannot be combined with --focus or --editor-mode off.");
        string dirty = Get("--if-dirty") ?? "fail";
        if (wait is not ("ready" or "started") || mode is not ("auto" or "attach" or "off")
            || dirty is not ("fail" or "save") || !int.TryParse(Get("--timeout") ?? "120", out int timeout) || timeout is < 1 or > 86400)
            throw new ArgumentException("Expected started|ready, auto|attach|off, fail|save and timeout in seconds (1..86400).");
        string? graphics = Get("--graphics")?.ToLowerInvariant() switch
        {
            null or "auto" => null, "metal" or "mtl" => "Metal", "vulkan" or "vk" => "Vulkan",
            "gl" or "ogl" or "opengl" => "OpenGL",
            "d3d11" or "dx11" or "direct3d11" or "directx11" => "Direct3D11",
            "d3d12" or "dx12" or "direct3d12" or "directx12" => "Direct3D12",
            "webgpu" or "wgpu" => "WebGPU", "webgl2" or "webgl" or "gles3" or "gles" => "WebGL2",
            _ => throw new ArgumentException("Unknown graphics backend.")
        };
        if (headless && graphics is not (null or "Metal" or "Vulkan" or "Direct3D11" or "Direct3D12"))
            throw new ArgumentException("Headless capture supports --graphics auto, metal, vulkan, d3d11 or d3d12.");
        return new(root, Get("--editor"), Get("--engine-root"), graphics, wait, timeout, args.Contains("--focus"), mode, dirty, headless);
    }
}

/// <summary>Discovery is advisory. Validate the OS peer, initialized SDK server and bound
/// project before forwarding any tool arguments. Never retry a dispatched call.</summary>
internal sealed class EditorConnection(McpClient client, EditorInstance state) : IAsyncDisposable
{
    public McpClient Client => client;
    public EditorInstance State => state;
    public ValueTask DisposeAsync() => Client.DisposeAsync();

    public static async Task<EditorConnection?> ConnectAsync(ProjectDescriptor project, CancellationToken ct)
    {
        var hint = EditorInstance.Read(project.ProjectRoot);
        if (hint == null || !hint.IsRunning() || !ProjectGate.Occupied(project.ProjectRoot)) return null;
        if (!Guid.TryParseExact(hint.InstanceId, "N", out _) || hint.Endpoint != EditorInstance.Address(hint.InstanceId)
            || hint.ProjectRoot != project.ProjectRoot || hint.ProjectId != project.ProjectId ||
            hint.ProtocolVersion != ProtocolConstants.CurrentVersion)
            throw new EditorFailure("INSTANCE_MISMATCH", "discovery", "Instance metadata does not match the project or protocol.");

        var pipe = new NamedPipeClientStream(".", hint.Endpoint, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        McpClient? session = null;
        try
        {
            await pipe.ConnectAsync(1500, ct);
            if (PeerPid(pipe) != hint.Pid)
                throw new EditorFailure("INSTANCE_MISMATCH", "peer", "Unexpected IPC server process.");
            session = await McpClient.CreateAsync(new StreamClientTransport(pipe, pipe),
                new McpClientOptions { ClientInfo = new() { Name = "xengine-cli", Version = ProtocolConstants.CurrentVersion } },
                cancellationToken: ct);
            if (session.ServerInfo.Name != hint.InstanceId || session.ServerInfo.Version != hint.ProtocolVersion)
                throw new EditorFailure("INSTANCE_MISMATCH", "initialize", "Unexpected editor instance or protocol.");
            var response = await session.CallToolAsync("_editor_status", cancellationToken: ct);
            var actual = response.StructuredContent?.Deserialize<EditorInstance>(JsonSerializerOptions.Web);
            if (actual == null || actual.InstanceId != hint.InstanceId || actual.Pid != hint.Pid ||
                actual.StartTimeUtc != hint.StartTimeUtc || actual.ProjectRoot != project.ProjectRoot ||
                actual.ProjectId != project.ProjectId || actual.Endpoint != hint.Endpoint || actual.ProtocolVersion != hint.ProtocolVersion)
                throw new EditorFailure("INSTANCE_MISMATCH", "handshake", "Handshake identity mismatch.");
            return new(session, actual);
        }
        catch
        {
            pipe.Dispose();
            if (session != null) await session.DisposeAsync();
            throw;
        }
    }

    private static int PeerPid(NamedPipeClientStream pipe)
    {
        var handle = pipe.SafePipeHandle.DangerousGetHandle();
        if (OperatingSystem.IsWindows()) return GetNamedPipeServerProcessId(handle, out int pid) ? pid : -1;
        bool mac = OperatingSystem.IsMacOS();
        int length = mac ? 4 : 12;
        // Darwin: SOL_LOCAL / LOCAL_PEERPID. Linux: SOL_SOCKET / SO_PEERCRED (pid, uid, gid).
        return getsockopt((int)handle, mac ? 0 : 1, mac ? 2 : 17, out var peer, ref length) == 0 ? peer.Pid : -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Peer { public int Pid, Uid, Gid; }
    [DllImport("libc")] private static extern int getsockopt(int fd, int level, int name, out Peer peer, ref int length);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(IntPtr handle, out int pid);

    public async Task ControlAsync(string name, CancellationToken ct)
    {
        var result = await Client.CallToolAsync(name, cancellationToken: ct);
        if (result.IsError == true)
            throw new EditorFailure(result.StructuredContent?.GetProperty("code").GetString() ?? "EDITOR_BUSY",
                "control", $"Keep the editor open and save changes in {State.ScenePath ?? "the editor"} before retrying.");
    }

    public static async Task<EditorInstance> WaitAsync(EditorOptions options, bool launch, CancellationToken ct)
    {
        var project = ProjectIdentity.RequireProject(options.Root);
        FileStream? gate = null;
        Process? child = null;
        bool started = false;
        bool attached = false;
        string phase = "discovery";
        try
        {
            if (launch)
            {
                gate = await ProjectGate.AcquireAsync(project.ProjectRoot, "start", ct);
                // A previous CLI may have timed out before the GUI acquired its lease.
                // Reuse its pending launch only if both the PID and process start time match.
                if (gate.Length == 12)
                {
                    using var reader = new BinaryReader(gate, Encoding.UTF8, leaveOpen: true);
                    int pid = reader.ReadInt32();
                    long ticks = reader.ReadInt64();
                    try
                    {
                        var pending = Process.GetProcessById(pid);
                        if (!pending.HasExited && pending.StartTime.ToUniversalTime().Ticks == ticks) child = pending;
                        else pending.Dispose();
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
                }
            }
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await using var connection = await ConnectAsync(project, ct);
                if (connection != null)
                {
                    attached = true;
                    gate?.SetLength(0);
                    gate?.Dispose();
                    gate = null;
                    var s = connection.State;
                    phase = s.Status;
                    options.CheckGraphics(s);
                    if (phase == "ready" || options.Wait == "started")
                    {
                        if (options.Focus) await connection.ControlAsync("_editor_focus", ct);
                        return s with { Reused = !started || child?.Id != s.Pid };
                    }
                    if (phase == "scene_failed") throw new EditorFailure("SCENE_FAILED", phase, s.LastError!);
                    if (phase == "compile_failed") throw new EditorFailure("COMPILE_FAILED", phase, s.LastError ?? "Fix script errors.");
                }
                else if (attached)
                    throw new EditorFailure("EDITOR_EXITED", phase, "Editor closed while waiting. Reopen explicitly.");
                else if (child != null)
                {
                    if (child.HasExited) throw new EditorFailure("EDITOR_EXITED", phase, $"Editor exited with code {child.ExitCode}. Check Logs/Editor.log.");
                }
                else if (launch)
                {
                    if (ProjectGate.Occupied(project.ProjectRoot)) throw Offline(project.ProjectRoot);
                    phase = "starting";
                    child = Start(options, project.ProjectRoot);
                    started = true;
                    gate!.SetLength(0);
                    gate.Position = 0;
                    using var writer = new BinaryWriter(gate, Encoding.UTF8, leaveOpen: true);
                    writer.Write(child.Id);
                    writer.Write(child.StartTime.ToUniversalTime().Ticks);
                }
                await Task.Delay(200, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new EditorFailure("TIMEOUT", phase, "Wait expired. Inspect editor status before retrying.", true);
        }
        finally { gate?.Dispose(); child?.Dispose(); }
    }

    public static EditorFailure Offline(string root)
    {
        if (!ProjectGate.Occupied(root))
            return new("EDITOR_OFFLINE", "discovery", "Open the project first.", true, projectRoot: root);

        // A legacy socket may be stale. Use it only as a diagnostic hint, never as an IPC endpoint.
        bool legacy = File.Exists(Path.Combine(root, "Temp", "xengine-live.sock"));
        return new("EDITOR_IPC_DISABLED", "discovery",
            legacy ? "The project is locked and a legacy xengine-live socket was found. Editors started with --serve use stdio only."
                   : "The project is locked by an editor without native IPC.",
            nextStep: legacy ? "Save your work and close the legacy editor. Stop the old launcher if it reopens the project. Then run xengine open in the project directory."
                             : "In the editor, choose AI/MCP > Enable IPC for this session. If unavailable, save and close the editor, then run xengine open in the project directory.",
            projectRoot: root);
    }

    public static async Task<object> CloseAsync(EditorOptions options, CancellationToken ct)
    {
        var s = await CloseInstanceAsync(options, ct);
        return new { status = "closed", s.ProjectRoot, s.InstanceId, s.Pid };
    }

    internal static async Task<EditorInstance> CloseInstanceAsync(EditorOptions options, CancellationToken ct)
    {
        var project = ProjectIdentity.RequireProject(options.Root);
        await using var connection = await ConnectAsync(project, ct) ?? throw Offline(project.ProjectRoot);
        var s = connection.State;
        if (options.Headless) options.CheckGraphics(s);
        try { await connection.ControlAsync(options.IfDirty == "save" ? "_editor_save_close" : "_editor_close", ct); }
        catch (Exception e) when (e is not EditorFailure)
        {
            // Shutdown can close the transport before the SDK flushes the reply. Observe
            // the original process for a bounded grace period without resending the command.
            long end = Environment.TickCount64 + 5000;
            while (s.IsRunning() && !ct.IsCancellationRequested && Environment.TickCount64 < end)
                await Task.Delay(100);
            if (s.IsRunning()) throw new EditorFailure("OUTCOME_UNKNOWN", "close", "Check status before retrying.");
        }
        while (s.IsRunning() || ProjectGate.Occupied(project.ProjectRoot))
        {
            if (ct.IsCancellationRequested)
                throw new EditorFailure("OUTCOME_UNKNOWN", "close", "Check status before retrying.");
            await Task.Delay(100);
        }
        return s;
    }

    private static Process Start(EditorOptions options, string root)
    {
        string editor = options.ResolveEditor();
        var start = new ProcessStartInfo(editor) { WorkingDirectory = Path.GetDirectoryName(editor)!, UseShellExecute = false };
        if (OperatingSystem.IsWindows())
        {
            // The IPC editor outlives the CLI. Route stdio to NUL and keep even unused
            // inheritable pipe handles out of the child so callers see EOF on CLI exit.
            start.StartDetached = true;
            start.InheritedHandles = [];
        }
        else
        {
            // No project text is evaluated by the shell. exec preserves the pid tracked during startup.
            start.FileName = "/bin/sh";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("trap '' HUP; exec \"$@\" </dev/null >/dev/null 2>&1");
            start.ArgumentList.Add("xengine");
            start.ArgumentList.Add(editor);
        }
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(root);
        start.ArgumentList.Add("--ipc");
        if (options.Headless)
        {
            start.ArgumentList.Add("--headless");
            if (options.Graphics != null) start.ArgumentList.Add($"--graphics={options.Graphics}");
        }
        else
        {
            // The windowed editor controls GLFW activation separately from the console.
            if (!options.Focus) start.ArgumentList.Add("--background");
            string? graphics = options.Graphics ?? (OperatingSystem.IsMacOS() ? "metal" : null);
            if (graphics != null) start.ArgumentList.Add($"--graphics={graphics}");
        }
        return Process.Start(start) ?? throw new IOException("Could not launch editor.");
    }
}
