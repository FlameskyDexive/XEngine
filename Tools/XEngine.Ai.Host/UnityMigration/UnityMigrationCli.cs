using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>CLI dispatch adapter for all <c>unity-*</c> migration commands.</summary>
internal static class UnityMigrationCli
{
    /// <summary>
    /// Runs standalone read-only inspection commands (<c>unity-scan</c>, <c>unity-audit-code</c>,
    /// <c>unity-inspect</c>) even before a target <c>.xengine</c> project has been created.
    /// </summary>
    public static bool TryRunStandalone(HostCommand command, IReadOnlyList<string> args, out object? result)
    {
        result = null;
        if (command is not (HostCommand.UnityScan or HostCommand.UnityAuditCode or HostCommand.UnityInspect))
            return false;

        // If the caller passed --project or is inside an XEngine project and requested --write-plan,
        // let the normal project-scoped path run so plan files land in that project.
        if (command == HostCommand.UnityScan && CliRunner.GetFlag(args, "--write-plan"))
            return false;

        result = command switch
        {
            HostCommand.UnityScan => UnityProjectScanner.Scan(
                CliRunner.GetRequiredOption(args, "--unity-project"), null, writePlan: false),
            HostCommand.UnityAuditCode => UnityCodeAuditor.Audit(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                CliRunner.GetOptionalOption(args, "--output")),
            HostCommand.UnityInspect => UnityProjectScanner.InspectYaml(
                CliRunner.GetRequiredOption(args, "--file"),
                ParseOptionalInt(CliRunner.GetOptionalOption(args, "--class-id")),
                CliRunner.GetIntOption(args, "--max-docs", 200)),
            _ => null,
        };
        return result is not null;
    }

    public static async Task<object> InvokeAsync(HostCommand command, IReadOnlyList<string> args, IServiceProvider services)
    {
        var project = services.GetRequiredService<ProjectDescriptor>();
        return command switch
        {
            HostCommand.UnityScan => UnityProjectScanner.Scan(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project.ProjectRoot,
                CliRunner.GetFlag(args, "--write-plan")),
            HostCommand.UnityMapPackages => UnityProjectScanner.MapPackages(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                services,
                project.ProjectRoot,
                CliRunner.GetFlag(args, "--apply"),
                CliRunner.GetOptionalOption(args, "--source-mode") ?? "auto",
                CliRunner.GetFlag(args, "--dry-run")),
            HostCommand.UnityAuditCode => UnityCodeAuditor.Audit(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                ResolveOptionalPath(project.ProjectRoot, CliRunner.GetOptionalOption(args, "--output"))),
            HostCommand.UnityInspect => UnityProjectScanner.InspectYaml(
                CliRunner.GetRequiredOption(args, "--file"),
                ParseOptionalInt(CliRunner.GetOptionalOption(args, "--class-id")),
                CliRunner.GetIntOption(args, "--max-docs", 200)),
            HostCommand.UnityMigrateSettings => await UnitySettingsMigrator.MigrateAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<ProjectSettingsService>(),
                CliRunner.GetOptionalOption(args, "--sections"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-migrate-settings",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-migrate-settings"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityConvertPipeline => await UnityPipelineConverter.ConvertAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<ProjectSettingsService>(),
                CliRunner.GetOptionalOption(args, "--destination-folder") ?? "Assets/Settings/Pipeline",
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-pipeline",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-convert-pipeline"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityImportRaw => await UnityRawAssetImporter.ImportRawAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
                CliRunner.GetOptionalOption(args, "--destination") ?? "Assets/Migrated",
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                CliRunner.GetOptionalOption(args, "--path-map"),
                !CliRunner.GetFlag(args, "--no-overwrite"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-import-raw",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-import-raw"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityConvertMaterials => await UnityMaterialConverter.ConvertAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
                CliRunner.GetOptionalOption(args, "--destination") ?? "Assets/Migrated",
                CliRunner.GetOptionalOption(args, "--shader-map"),
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                CliRunner.GetOptionalOption(args, "--path-map"),
                !CliRunner.GetFlag(args, "--no-overwrite"),
                CliRunner.GetFlag(args, "--srgb-to-linear"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-materials",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-convert-materials"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityConvertClips => await UnityAnimClipConverter.ConvertAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
                CliRunner.GetOptionalOption(args, "--destination") ?? "Assets/Migrated",
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                CliRunner.GetOptionalOption(args, "--path-map"),
                !CliRunner.GetFlag(args, "--no-overwrite"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-clips",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-convert-clips"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityConvertControllers => await UnityControllerConverter.ConvertAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
                CliRunner.GetOptionalOption(args, "--destination") ?? "Assets/Migrated",
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                CliRunner.GetOptionalOption(args, "--path-map"),
                CliRunner.GetFlag(args, "--drop-transitions"),
                !CliRunner.GetFlag(args, "--no-overwrite"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-controllers",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-convert-controllers"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityConvertPrefabs => await UnityPrefabConverter.ConvertAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
                CliRunner.GetOptionalOption(args, "--destination") ?? "Assets/Migrated",
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                CliRunner.GetOptionalOption(args, "--path-map"),
                !CliRunner.GetFlag(args, "--no-overwrite"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-prefabs",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-convert-prefabs"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityConvertScenes => await UnitySceneConverter.ConvertAsync(
                CliRunner.GetRequiredOption(args, "--unity-project"),
                project,
                services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
                CliRunner.GetOptionalOption(args, "--destination") ?? "Assets/Migrated",
                CliRunner.GetOptionalOption(args, "--include"),
                CliRunner.GetOptionalOption(args, "--exclude"),
                CliRunner.GetOptionalOption(args, "--path-map"),
                !CliRunner.GetFlag(args, "--no-overwrite"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-scenes",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-convert-scenes"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityRebindScripts => await UnityScriptRebinder.RebindAsync(
                project,
                services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
                CliRunner.GetOptionalOption(args, "--default-assembly"),
                XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-rebind-scripts",
                    CliRunner.GetOptionalOption(args, "--intent"),
                    CliRunner.GetOptionalOption(args, "--idempotency-key") ?? "unity-rebind-scripts"),
                CliRunner.GetFlag(args, "--dry-run")).ConfigureAwait(false),
            HostCommand.UnityVerify => UnityMigrationVerifier.Verify(
                project,
                CliRunner.GetOptionalOption(args, "--scope"),
                CliRunner.GetFlag(args, "--strict"),
                !CliRunner.GetFlag(args, "--no-report")),
            _ => throw new InvalidOperationException($"Unsupported unity migration command: {command}"),
        };
    }

    private static string? ResolveOptionalPath(string projectRoot, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return Path.IsPathRooted(path) ? path : Path.Combine(projectRoot, path);
    }

    private static int? ParseOptionalInt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return int.TryParse(raw, out int v) ? v : throw new ArgumentException($"Expected integer, got '{raw}'.");
    }
}
