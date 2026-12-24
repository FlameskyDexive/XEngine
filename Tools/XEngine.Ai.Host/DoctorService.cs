using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>
/// Runs environment diagnostics and returns a structured <see cref="DoctorReport"/>. Each check
/// is independent and returns Passed/Warning/Failed/Skipped with a suggested action so an agent
/// can self-heal (XMcp.DoctorService pattern). De-Unity-ified: checks .NET, the XEngine project
/// file, the solution, and protocol version rather than Unity/UPM.
/// </summary>
internal sealed class DoctorService
{
    private readonly ProjectDescriptor _project;

    public DoctorService(ProjectDescriptor project)
    {
        _project = project;
    }

    public async Task<DoctorReport> RunAsync(CancellationToken cancellationToken)
    {
        List<DoctorCheck> checks =
        [
            CheckDotNetRuntime(),
            CheckProjectDirectory(),
            CheckProjectFile(),
            CheckSolution(),
            CheckGitBranch(),
            CheckProtocolVersion(),
        ];

        var probe = await HealthService.ProbeAsync(_project, cancellationToken);
        checks.Add(new("editor-ipc", probe.Instance == null ? DoctorStatus.Warning : DoctorStatus.Passed,
            probe.Instance?.Status ?? probe.Error ?? "offline", "Use editor status or project open.",
            JsonSerializer.SerializeToElement(new { probe.Instance, tools = probe.Tools.Select(t => t.Name) }, JsonOutput.Options)));
        string config = Path.Combine(_project.ProjectRoot, ".mcp.json");
        try
        {
            var layout = XEngine.Ai.Harness.EngineLocator.Locate(AppContext.BaseDirectory);
            bool runnable = layout != null && File.Exists(layout.Cli.Command) && layout.Cli.BaseArgs.All(File.Exists);
            checks.Add(new("cli-executable", runnable ? DoctorStatus.Passed : DoctorStatus.Warning,
                layout?.Cli.Command ?? "CLI not found", "Check the installation and the dotnet host path."));
            checks.Add(new("project-root", Directory.Exists(_project.ProjectRoot) ? DoctorStatus.Passed : DoctorStatus.Failed,
                _project.ProjectRoot));
            var plan = layout == null ? null : XEngine.Ai.Harness.HarnessInstaller.Preview(_project.ProjectRoot, layout);
            checks.Add(new("mcp-config", runnable && plan is { Changed: false, Conflict: null } ? DoctorStatus.Passed : DoctorStatus.Warning,
                plan?.Conflict ?? config, "Preview harness upgrade --dry-run. Check client trust and reload the session separately."));
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException)
        {
            checks.Add(new("mcp-config", DoctorStatus.Warning, e.Message, "Inspect .mcp.json before migration."));
        }
        DoctorStatus overall = checks switch
        {
            _ when checks.Any(c => c.Status == DoctorStatus.Failed) => DoctorStatus.Failed,
            _ when checks.Any(c => c.Status == DoctorStatus.Warning) => DoctorStatus.Warning,
            _ => DoctorStatus.Passed,
        };

        return new DoctorReport(
            Status: overall,
            ProjectId: _project.ProjectId,
            Checks: checks,
            CheckedAtUtc: DateTimeOffset.UtcNow);
    }

    private DoctorCheck CheckDotNetRuntime()
    {
        Version version = Environment.Version;
        // The Host targets net11.0; warn if somehow running under an older runtime.
        if (version.Major < 11)
        {
            return new DoctorCheck(
                "dotnet-runtime",
                DoctorStatus.Warning,
                $"Running on .NET runtime {version}; XEngine targets .NET 11.",
                "Install the .NET 11 SDK.");
        }

        return new DoctorCheck(
            "dotnet-runtime",
            DoctorStatus.Passed,
            $"Running on .NET runtime {version}.");
    }

    private DoctorCheck CheckProjectDirectory()
    {
        return Directory.Exists(_project.ProjectRoot)
            ? new DoctorCheck("project-directory", DoctorStatus.Passed, _project.ProjectRoot)
            : new DoctorCheck(
                "project-directory",
                DoctorStatus.Failed,
                $"Project directory not found: {_project.ProjectRoot}",
                "Pass --project <path> pointing at an XEngine project root.");
    }

    private DoctorCheck CheckProjectFile()
    {
        string? xengineFile = Directory.GetFiles(_project.ProjectRoot, "*.xengine").FirstOrDefault();
        return xengineFile is not null
            ? new DoctorCheck("project-file", DoctorStatus.Passed, Path.GetFileName(xengineFile))
            : new DoctorCheck(
                "project-file",
                DoctorStatus.Warning,
                "No *.xengine project file found (running against a non-game project, e.g. the engine repo).",
                null);
    }

    private DoctorCheck CheckSolution()
    {
        return _project.SolutionPath is not null && File.Exists(_project.SolutionPath)
            ? new DoctorCheck("solution", DoctorStatus.Passed, _project.SolutionPath)
            : new DoctorCheck(
                "solution",
                DoctorStatus.Warning,
                "XEngine.sln not found at project root (code-symbol/reference tools will be unavailable).",
                "Run xengine-cli against the engine repo root, or a project with a linked solution.");
    }

    private DoctorCheck CheckGitBranch()
    {
        return _project.GitBranch is not null
            ? new DoctorCheck("git-branch", DoctorStatus.Passed, _project.GitBranch)
            : new DoctorCheck("git-branch", DoctorStatus.Skipped, "Not a git repository.");
    }

    private DoctorCheck CheckProtocolVersion()
    {
        return new DoctorCheck(
            "protocol-version",
            DoctorStatus.Passed,
            $"Protocol {ProtocolConstants.CurrentVersion}, Host {typeof(DoctorService).Assembly.GetName().Version}.");
    }
}
