using System;
using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Game-development MCP tools for Unity-to-XEngine project conversion. Registered in BOTH user and
/// engine-dev editions (no EngineDev restriction) so developers who only installed the Editor can
/// convert Unity projects directly via MCP or CLI.
/// </summary>
[McpServerToolType]
public static class UnityMigrationTools
{
    [McpServerTool(Name = "unity_scan", UseStructuredContent = true)]
    [Description("Read-only audit of an opened Unity project: version, render pipeline (Built-in/URP/HDRP), asset inventory, Unity-to-XEngine package recommendations, custom shader catalog, legacy FBX detection, middleware detection, and optional migration plan generation (.xengine/migration/plan.json).")]
    public static UnityScanResult Scan(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root (folder containing Assets/). Read-only.")] string unityProjectPath,
        [Description("If true, write .xengine/migration/plan.json and shader-map.draft.json in the current XEngine project. Default true.")] bool writePlan = true)
    {
        string? targetRoot = services.GetService<ProjectDescriptor>()?.ProjectRoot;
        return UnityProjectScanner.Scan(unityProjectPath, targetRoot, writePlan);
    }

    [McpServerTool(Name = "unity_map_packages", UseStructuredContent = true)]
    [Description("Map a Unity project's Packages/manifest.json and Assets/ middleware (UGUI->XGUI, Cinemachine->CameraRig, InputSystem, ProBuilder->GeometryBuilder, MagicaCloth->BoneCloth, 2D, Spine, FairyGUI, Navigation, Timeline, Terrain, PostProcessing, VFX) to XEngine packages. Pass apply=true to update Packages/manifest.json.")]
    public static UnityPackageMapResult MapPackages(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("If true, add mapped com.xengine.* packages to the target project's Packages/manifest.json. Default false.")] bool apply = false,
        [Description("Specifier mode for added packages: auto | embed | local. Default 'auto'.")] string sourceMode = "auto",
        [Description("Preview without writing Packages/manifest.json. Default false.")] bool dryRun = false)
    {
        string? targetRoot = services.GetService<ProjectDescriptor>()?.ProjectRoot;
        return UnityProjectScanner.MapPackages(unityProjectPath, services, targetRoot, apply, sourceMode, dryRun);
    }

    [McpServerTool(Name = "unity_audit_code", UseStructuredContent = true)]
    [Description("Static audit of a Unity project's C# scripts and shaders: classifies migration effort, flags coroutines for XTask conversion, maps namespaces to XEngine equivalents, and outputs a prioritized porting queue.")]
    public static UnityCodeAuditResult AuditCode(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Optional comma-separated include globs relative to Unity Assets/.")] string? include = null,
        [Description("Optional comma-separated exclude globs relative to Unity Assets/.")] string? exclude = null,
        [Description("Optional JSON output path (e.g. .xengine/migration/code-audit.json).")] string? outputPath = null)
    {
        string? resolvedOut = outputPath;
        if (!string.IsNullOrWhiteSpace(outputPath) && !Path.IsPathRooted(outputPath))
        {
            string? targetRoot = services.GetService<ProjectDescriptor>()?.ProjectRoot;
            if (targetRoot is not null) resolvedOut = Path.Combine(targetRoot, outputPath);
        }
        return UnityCodeAuditor.Audit(unityProjectPath, include, exclude, resolvedOut);
    }

    [McpServerTool(Name = "unity_inspect", UseStructuredContent = true)]
    [Description("Inspect any Unity YAML serialized file (.prefab, .unity, .mat, .controller, .anim, .asset, .meta) as structured JSON: document class IDs, names, top keys, and referenced Unity GUIDs.")]
    public static UnityYamlInspectResult InspectYaml(
        [Description("Absolute path to the Unity YAML file to inspect.")] string filePath,
        [Description("Optional Unity ClassID filter (e.g. 1=GameObject, 21=Material, 114=MonoBehaviour, 198=ParticleSystem).")] int? classId = null,
        [Description("Max documents to return (1-2000). Default 200.")] int maxDocs = 200)
        => UnityProjectScanner.InspectYaml(filePath, classId, maxDocs);

    [McpServerTool(Name = "unity_migrate_settings", UseStructuredContent = true)]
    [Description("Migrate Unity ProjectSettings/*.asset (tags/layers, physics gravity & collision matrix, time, build scenes, player metadata) into native XEngine ProjectSettings/*.yaml files.")]
    public static Task<UnitySettingsMigrationResult> MigrateSettings(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Comma-separated sections to migrate: tags,physics,time,build,player (default all).")] string? sections = null,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-migrate-settings",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnitySettingsMigrator.MigrateAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<ProjectSettingsService>(),
            sections,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-migrate-settings", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_convert_pipeline", UseStructuredContent = true)]
    [Description("Convert Unity URP or Built-in render pipeline assets, renderer data, quality shadow/AA settings, and VolumeProfiles into native XEngine Standard Render Pipeline assets (.pipeline, .renderer, .volumeprofile) and bind them in ProjectSettings/Graphics.yaml.")]
    public static Task<UnityPipelineConversionResult> ConvertPipeline(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Destination folder for generated .pipeline/.renderer assets. Default 'Assets/Settings/Pipeline'.")] string destinationFolder = "Assets/Settings/Pipeline",
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-convert-pipeline",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnityPipelineConverter.ConvertAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<ProjectSettingsService>(),
            destinationFolder,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-pipeline", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_import_raw", UseStructuredContent = true)]
    [Description("Batch import raw assets (models, textures, audio, fonts, .inputactions, Spine, raw data) from an opened Unity project using XEngine's standard GUID strategy, aligning TextureImporter (including 2D Sprite slices) and ModelImporter (unitScale, animationType, clipAnimations events) settings, and writing .xengine/migration/unity-guid-map.json and unity-anim-events.json.")]
    public static Task<UnityRawImportResult> ImportRaw(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Destination root inside the XEngine project. Default 'Assets/Migrated'.")] string destinationRoot = "Assets/Migrated",
        [Description("Optional comma-separated include globs relative to Unity Assets/.")] string? include = null,
        [Description("Optional comma-separated exclude globs relative to Unity Assets/.")] string? exclude = null,
        [Description("Optional JSON object (or @file) mapping source folder prefixes to destination prefixes.")] string? pathMap = null,
        [Description("Overwrite existing raw assets (preserves existing .meta GUID). Default true.")] bool overwrite = true,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-import-raw",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnityRawAssetImporter.ImportRawAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
            destinationRoot, include, exclude, pathMap, overwrite,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-import-raw", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_convert_materials", UseStructuredContent = true)]
    [Description("Convert Unity YAML .mat assets into native XEngine Echo .mat assets with built-in URP/BiRP shader mapping plus optional shader-map.json rules, resolving textures through unity-guid-map.json and preserving existing .meta GUIDs on overwrite.")]
    public static Task<UnityMaterialConvertResult> ConvertMaterials(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Destination root inside the XEngine project. Default 'Assets/Migrated'.")] string destinationRoot = "Assets/Migrated",
        [Description("Optional path to shader-map.json (defaults to .xengine/migration/shader-map.json if present).")] string? shaderMapPath = null,
        [Description("Optional comma-separated include globs relative to Unity Assets/.")] string? include = null,
        [Description("Optional comma-separated exclude globs relative to Unity Assets/.")] string? exclude = null,
        [Description("Optional JSON object (or @file) mapping source folder prefixes to destination prefixes.")] string? pathMap = null,
        [Description("Overwrite existing materials (preserves .meta GUID). Default true.")] bool overwrite = true,
        [Description("Convert default color properties from sRGB to linear. Default false.")] bool srgbToLinear = false,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-convert-materials",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnityMaterialConverter.ConvertAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
            destinationRoot, shaderMapPath, include, exclude, pathMap, overwrite, srgbToLinear,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-materials", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_convert_clips", UseStructuredContent = true)]
    [Description("Convert standalone Unity YAML .anim files (ClassID 74) into native XEngine Echo .anim clips (TRS/Euler bone curves, blend shapes, generic float curves, sprite tracks, and animation events), updating unity-guid-map.json.")]
    public static Task<UnityClipConvertResult> ConvertClips(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Destination root inside the XEngine project. Default 'Assets/Migrated'.")] string destinationRoot = "Assets/Migrated",
        [Description("Optional comma-separated include globs relative to Unity Assets/.")] string? include = null,
        [Description("Optional comma-separated exclude globs relative to Unity Assets/.")] string? exclude = null,
        [Description("Optional JSON object (or @file) mapping source folder prefixes to destination prefixes.")] string? pathMap = null,
        [Description("Overwrite existing clips (preserves .meta GUID). Default true.")] bool overwrite = true,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-convert-clips",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnityAnimClipConverter.ConvertAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
            destinationRoot, include, exclude, pathMap, overwrite,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-clips", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_convert_controllers", UseStructuredContent = true)]
    [Description("Convert Unity YAML .controller and .overrideController files into native XEngine Echo AnimatorControllers (layers, sub-state-machines, parameters, states, transitions, BlendTrees), resolving motions to standalone .anim clips or FBX subassets and running animator validation.")]
    public static Task<UnityControllerConvertResult> ConvertControllers(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Destination root inside the XEngine project. Default 'Assets/Migrated'.")] string destinationRoot = "Assets/Migrated",
        [Description("Optional comma-separated include globs relative to Unity Assets/.")] string? include = null,
        [Description("Optional comma-separated exclude globs relative to Unity Assets/.")] string? exclude = null,
        [Description("Optional JSON object (or @file) mapping source folder prefixes to destination prefixes.")] string? pathMap = null,
        [Description("If true, strip state transitions (useful for code-driven state machines). Default false.")] bool dropTransitions = false,
        [Description("Overwrite existing controllers (preserves .meta GUID). Default true.")] bool overwrite = true,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-convert-controllers",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnityControllerConverter.ConvertAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
            destinationRoot, include, exclude, pathMap, dropTransitions, overwrite,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-controllers", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_convert_prefabs", UseStructuredContent = true)]
    [Description("Convert Unity YAML .prefab assets into native XEngine Echo .prefab files (static/component/VFX/UGUI->XGUI/CameraRig) or emit FBX-first authoritative recipes (.xengine/migration/model-prefab-recipes.json) for skinned character prefabs, recording custom MonoBehaviour bindings for post-port rebinding.")]
    public static Task<UnityPrefabConvertResult> ConvertPrefabs(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Destination root inside the XEngine project. Default 'Assets/Migrated'.")] string destinationRoot = "Assets/Migrated",
        [Description("Optional comma-separated include globs relative to Unity Assets/.")] string? include = null,
        [Description("Optional comma-separated exclude globs relative to Unity Assets/.")] string? exclude = null,
        [Description("Optional JSON object (or @file) mapping source folder prefixes to destination prefixes.")] string? pathMap = null,
        [Description("Overwrite existing prefabs (preserves .meta GUID). Default true.")] bool overwrite = true,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-convert-prefabs",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnityPrefabConverter.ConvertAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
            destinationRoot, include, exclude, pathMap, overwrite,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-prefabs", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_convert_scenes", UseStructuredContent = true)]
    [Description("Convert Unity YAML .unity scenes into native XEngine Echo .scene files (hierarchy, components including UGUI->XGUI and Cinemachine->CameraRig, PrefabInstance 1001 expansion with overrides, RenderSettings 104 -> Fog/Ambient/Skybox) and catalog ScriptableObject .asset files for script rebinding.")]
    public static Task<UnitySceneConvertResult> ConvertScenes(
        IServiceProvider services,
        [Description("Path to the opened source Unity project root.")] string unityProjectPath,
        [Description("Destination root inside the XEngine project. Default 'Assets/Migrated'.")] string destinationRoot = "Assets/Migrated",
        [Description("Optional comma-separated include globs relative to Unity Assets/.")] string? include = null,
        [Description("Optional comma-separated exclude globs relative to Unity Assets/.")] string? exclude = null,
        [Description("Optional JSON object (or @file) mapping source folder prefixes to destination prefixes.")] string? pathMap = null,
        [Description("Overwrite existing scenes (preserves .meta GUID). Default true.")] bool overwrite = true,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-convert-scenes",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnitySceneConverter.ConvertAsync(
            unityProjectPath,
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
            destinationRoot, include, exclude, pathMap, overwrite,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-convert-scenes", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_rebind_scripts", UseStructuredContent = true)]
    [Description("Scan ported C# scripts in the target XEngine project and rebind recorded custom MonoBehaviour components in .scene/.prefab files (scene-script-bindings.json) plus generate native Echo ScriptableObject .asset files (scriptable-objects.json).")]
    public static Task<UnityScriptRebindResult> RebindScripts(
        IServiceProvider services,
        [Description("Optional default assembly name for scripts outside any .asmdef (defaults to project name).")] string? defaultAssembly = null,
        [Description("Stable idempotency key.")] string idempotencyKey = "unity-rebind-scripts",
        [Description("Intent description for the journal.")] string? intent = null,
        [Description("Preview without writing. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
        => UnityScriptRebinder.RebindAsync(
            services.GetRequiredService<ProjectDescriptor>(),
            services.GetRequiredService<XEngine.Data.Provenance.ChangeJournal>(),
            defaultAssembly,
            XEngine.Data.Provenance.ChangeProvenance.ForTool("xengine-cli.unity-rebind-scripts", intent, idempotencyKey),
            dryRun,
            cancellationToken);

    [McpServerTool(Name = "unity_verify", UseStructuredContent = true)]
    [Description("Verify migrated XEngine project integrity offline: scan .scene/.prefab/.mat/.controller/.anim/.pipeline/.renderer/.volumeprofile/.asset files for dangling GUIDs, MissingMonoBehaviour components, invalid shaders, animator errors, and pending migration ledgers. Writes .xengine/migration/verify-report.json.")]
    public static UnityVerifyResult Verify(
        IServiceProvider services,
        [Description("Optional subfolder under Assets/ to scope verification (default entire Assets/).")] string? scopeFolder = null,
        [Description("If true, treat warnings as failure. Default false.")] bool strict = false,
        [Description("If true, write .xengine/migration/verify-report.json. Default true.")] bool writeReport = true)
        => UnityMigrationVerifier.Verify(
            services.GetRequiredService<ProjectDescriptor>(),
            scopeFolder,
            strict,
            writeReport);
}
