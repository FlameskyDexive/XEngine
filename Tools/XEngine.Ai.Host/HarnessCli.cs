using Microsoft.Extensions.DependencyInjection;
using XEngine.Ai.Harness;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>
/// harness install / status / upgrade / pack list|enable|disable and cli install|status|uninstall
/// verbs — the CLI entry to the same installer the editor and XHub share.
/// </summary>
internal static class HarnessCli
{
    public static HarnessInstallResult Install(IReadOnlyList<string> args, IServiceProvider services)
    {
        string projectRoot = services.GetRequiredService<ProjectDescriptor>().ProjectRoot;
        var result = HarnessInstaller.Install(projectRoot, GetOptionalOption(args, "--engine-root"));
        if (!result.Success) throw new EditorFailure("HARNESS_CONFLICT", "install", result.Error!);
        return result;
    }

    public static HarnessStatus Status(IServiceProvider services)
    {
        return HarnessInstaller.Status(services.GetRequiredService<ProjectDescriptor>().ProjectRoot);
    }

    public static object Upgrade(IReadOnlyList<string> args, IServiceProvider services)
    {
        string projectRoot = services.GetRequiredService<ProjectDescriptor>().ProjectRoot;
        if (args.Contains("--dry-run"))
        {
            var layout = EngineLocator.LocateFromProject(projectRoot, GetOptionalOption(args, "--engine-root"))
                ?? throw new ArgumentException("Cannot locate engine. Pass --engine-root.");
            return HarnessInstaller.Preview(projectRoot, layout);
        }
        HarnessStatus before = HarnessInstaller.Status(projectRoot);
        HarnessInstallResult result = Install(args, services);
        return new HarnessUpgradeResult(before.Installed, before.HarnessVersion, result);
    }

    public static WorkflowPackListResult PackList(IReadOnlyList<string> args, IServiceProvider services)
    {
        string projectRoot = services.GetRequiredService<ProjectDescriptor>().ProjectRoot;
        return WorkflowPackCatalog.List(projectRoot, GetOptionalOption(args, "--engine-root"));
    }

    public static WorkflowPackToggleResult PackEnable(IReadOnlyList<string> args, IServiceProvider services)
    {
        string projectRoot = services.GetRequiredService<ProjectDescriptor>().ProjectRoot;
        string packId = GetPackId(args);
        WorkflowPackToggleResult result = WorkflowPackCatalog.Enable(
            projectRoot, packId, GetOptionalOption(args, "--engine-root"), CliRunner.GetFlag(args, "--dry-run"));
        if (!result.Success) throw new InvalidOperationException(result.Error ?? $"Failed to enable pack '{packId}'.");
        return result;
    }

    public static WorkflowPackToggleResult PackDisable(IReadOnlyList<string> args, IServiceProvider services)
    {
        string projectRoot = services.GetRequiredService<ProjectDescriptor>().ProjectRoot;
        string packId = GetPackId(args);
        WorkflowPackToggleResult result = WorkflowPackCatalog.Disable(
            projectRoot, packId, CliRunner.GetFlag(args, "--dry-run"));
        if (!result.Success) throw new InvalidOperationException(result.Error ?? $"Failed to disable pack '{packId}'.");
        return result;
    }

    /// <summary>Runs <c>xengine cli install|status|uninstall</c> without requiring an XEngine project.</summary>
    public static object RunCliManagement(IReadOnlyList<string> args)
    {
        int cmdIndex = HostCommandParser.CommandIndex(args);
        string verb = cmdIndex >= 0 ? args[cmdIndex].ToLowerInvariant() : "";
        string action = verb switch
        {
            "cli-install" => "install",
            "cli-status" => "status",
            "cli-uninstall" => "uninstall",
            _ => args.ElementAtOrDefault(cmdIndex + 1)?.ToLowerInvariant() ?? "status",
        };

        var opts = new CliInstallOptions(
            EngineRoot: GetOptionalOption(args, "--engine-root"),
            ShimDirectory: GetOptionalOption(args, "--shim-dir"),
            ModifyUserPath: !CliRunner.GetFlag(args, "--no-path"),
            DryRun: CliRunner.GetFlag(args, "--dry-run"));

        return action switch
        {
            "install" => RequireSuccess(CliInstaller.Install(opts)),
            "status" => CliInstaller.Status(opts),
            "uninstall" => RequireSuccess(CliInstaller.Uninstall(opts)),
            _ => throw new ArgumentException($"Unknown cli subcommand '{action}'. Expected install | status | uninstall."),
        };
    }

    private static CliInstallResult RequireSuccess(CliInstallResult result)
    {
        if (!result.Success) throw new InvalidOperationException(result.Error ?? "CLI install operation failed.");
        return result;
    }

    private static string GetPackId(IReadOnlyList<string> args)
    {
        string? opt = GetOptionalOption(args, "--pack") ?? GetOptionalOption(args, "--id");
        if (!string.IsNullOrWhiteSpace(opt)) return opt!;

        // Accept positional pack id right after `harness-pack-enable <id>` or `harness-pack-disable <id>`.
        int cmdIndex = HostCommandParser.CommandIndex(args);
        if (cmdIndex >= 0 && cmdIndex + 1 < args.Count && !args[cmdIndex + 1].StartsWith("-", StringComparison.Ordinal))
            return args[cmdIndex + 1];

        throw new ArgumentException("Specify a workflow pack id (e.g. --pack unity-migration).");
    }

    private static string? GetOptionalOption(IReadOnlyList<string> args, string name)
    {
        for (int index = 0; index < args.Count; ++index)
        {
            if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
            {
                return index + 1 < args.Count ? args[index + 1] : null;
            }
        }
        return null;
    }
}

/// <summary>upgrade = install over an existing (or absent) harness; reports what was there before.</summary>
internal sealed record HarnessUpgradeResult(
    bool WasInstalled,
    string? PreviousVersion,
    HarnessInstallResult Result);
