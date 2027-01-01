using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>
/// Parsed Host options. <c>--project</c> selects the target XEngine project root; falls back to
/// the <c>XENGINE_PROJECT_ROOT</c> env var, then the nearest project containing the working directory.
/// <c>--edition</c> pins the tool surface (<c>engine-dev</c> | <c>user</c>); omitted/`auto` means
/// the Program resolves it from the project layout via <see cref="AiEditionDetector.Detect"/>.
/// </summary>
internal sealed record HostOptions(string ProjectRoot, AiEdition? Edition = null)
{
    public static HostOptions Parse(IReadOnlyList<string> args)
    {
        string? projectRoot = null;
        AiEdition? edition = null;

        for (int index = 0; index < args.Count; ++index)
        {
            if (string.Equals(args[index], "--edition", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Count)
                {
                    throw new ArgumentException("--edition requires a value (engine-dev, user, or auto).");
                }

                edition = AiEditionNames.TryParse(args[index + 1]);
                ++index;
                continue;
            }

            if (!string.Equals(args[index], "--project", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(args[index], "-p", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (index + 1 >= args.Count)
            {
                throw new ArgumentException("--project requires a project path argument.");
            }

            if (string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("--project requires a project path argument.");
            // Project-local launchers may append their bound root after the user's arguments.
            // Compare actual targets, retaining the first path for command-specific validation.
            string path = args[index + 1];
            if (projectRoot != null && ProjectIdentity.ResolveRoot(projectRoot) != ProjectIdentity.ResolveRoot(path))
                throw new ArgumentException("Conflicting --project paths. Specify only one project.");
            projectRoot ??= path;
            // Keep scanning: --edition may appear after --project.
            ++index;
        }

        projectRoot ??= Environment.GetEnvironmentVariable("XENGINE_PROJECT_ROOT");
        if (string.IsNullOrWhiteSpace(projectRoot)) projectRoot = FindContainingProject(Environment.CurrentDirectory);

        return new HostOptions(Path.GetFullPath(projectRoot), edition);
    }

    private static string FindContainingProject(string cwd)
    {
        // Search ancestors only. Never pick a sibling or an unrelated open editor.
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        for (var dir = new DirectoryInfo(cwd); dir != null; dir = dir.Parent)
        {
            if (dir.EnumerateFiles("*.xengine", options).Any()) return dir.FullName;
            if (File.Exists(Path.Combine(dir.FullName, "XEngine.sln"))) break;
        }
        return cwd;
    }
}

/// <summary>
/// The Host's top-level commands. Mirrors XMcp's enum but trimmed to the XEngine tool surface;
/// new commands are appended here as B1/B2/B3 tools land.
/// </summary>
internal enum HostCommand
{
    EditorCli,
    Serve,
    Health,
    Inspect,
    Capabilities,
    ProjectRoots,
    Doctor,
    PackageGraph,
    PackageList,
    PackageAdd,
    PackageRemove,
    PackageSearch,
    PackageInfo,
    PackageInstall,
    PackageUpdate,
    PackagePublish,
    ConfigExport,
    SceneList,
    SceneCreate,
    SceneHierarchy,
    PrefabHierarchy,
    PrefabObjectPatch,
    PrefabComponentPatch,
    AssetSearch,
    AssetInspect,
    AssetSubassets,
    AssetMeshStats,
    SceneColliderAdd,
    PrefabCreate,
    GenSubmit,
    GenStatus,
    GenFetch,
    GenEnsureBudget,
    CharacterWire,
    SpriteSlice,
    SpriteWire,
    StyleAnchorList,
    StyleAnchorUpsert,
    GenCandidates,
    GenCandidateChoose,
    GenCandidateDiscard,
    AssetImport,
    AssetMove,
    AssetDelete,
    AssetMetaInspect,
    AssetMetaPatch,
    AssetRefresh,
    MaterialCreate,
    MaterialInspect,
    MaterialPatch,
    ProjectSettingsInspect,
    ProjectSettingsPatch,
    AssetDataInspect,
    AssetDataPatch,
    VolumeInspect,
    VolumePatch,
    ShaderGraphInspect,
    ShaderGraphPatch,
    ShaderGraphCompile,
    VfxGraphInspect,
    VfxGraphPatch,
    VfxGraphCompile,
    VfxGraphNodes,
    VfxGraphCreate,
    XuiValidate,
    XuiInspect,
    XuiPatch,
    XuiScaffold,
    XuiI18nExtract,
    PsdInspect,
    PsdRender,
    XuiFromPsd,
    PxlValidate,
    PxlRender,
    SceneSettingsQuery,
    SceneSettingsPatch,
    CodeSymbols,
    FindInFile,
    ScriptCreate,
    ScriptDelete,
    ScriptApplyEdits,
    BuildProject,
    RunHeadless,
    GameInit,
    GameInspect,
    GameAssemble,
    GameVerify,
    GamePackage,
    GameCapture,
    RunTests,
    WorkflowList,
    WorkflowRun,
    SceneObjectPatch,
    SceneObjectCreate,
    SceneObjectDelete,
    SceneComponentAdd,
    AnimatorComponentAdd,
    SceneComponentRemove,
    SceneComponentPatch,
    AnimatorInspect,
    AnimatorValidate,
    AnimatorStateCreate,
    AnimatorStatePatch,
    AnimatorStateDelete,
    AnimatorTransitionCreate,
    AnimatorTransitionPatch,
    AnimatorTransitionDelete,
    AnimatorTransitionReorder,
    AnimatorParameterAdd,
    AnimatorParameterRemove,
    AnimatorLayerAdd,
    AnimatorLayerPatch,
    AnimatorStateMachineCreate,
    AnimatorStateMachineDelete,
    AnimatorStateMachineMove,
    ClipInspect,
    ClipRetarget,
    ClipPatch,
    ClipCurvePatch,
    ClipEventAdd,
    ClipEventPatch,
    ClipEventRemove,
    BlendTreeInspect,
    BlendTreePatch,
    OverrideControllerInspect,
    OverrideControllerPatch,
    AvatarMaskInspect,
    AvatarMaskPatch,
    NavInspect,
    NavQueryPath,
    NavExport,
    NavSettingsPatch,
    JournalQuery,
    OperationGet,
    // ★ P1-1: OperationCancel removed from the CLI surface — it threw NotImplementedException,
    // which misled the AI into thinking it could cancel a running op. Operations run inline in
    // this Host (XEngine has no Domain Reload, so no long-lived ops to cancel). If a future
    // long-running op lands, re-add with a real implementation.
    Call,
    SpineGenSlice,
    SpineGenFill,
    SpineGenRig,
    SpineGenSkin,
    SpineGenAnimate,
    HarnessInstall,
    HarnessStatus,
    HarnessUpgrade,
    HarnessPackList,
    HarnessPackEnable,
    HarnessPackDisable,
    CliManage,
    UnityScan,
    UnityMapPackages,
    UnityAuditCode,
    UnityInspect,
    UnityMigrateSettings,
    UnityConvertPipeline,
    UnityImportRaw,
    UnityConvertMaterials,
    UnityConvertClips,
    UnityConvertControllers,
    UnityConvertPrefabs,
    UnityConvertScenes,
    UnityRebindScripts,
    UnityVerify,
    ThreeAuthoring,
}

internal static class HostCommandParser
{
    // Expand terminal shortcuts before parsing. They share the same project checks,
    // cancellation, edition filtering and tools as their long forms.
    public static string[] ExpandShortcuts(string[] args)
    {
        var normalized = new List<string>(args.Length);
        foreach (string arg in args)
        {
            if (arg.StartsWith("--graphics=", StringComparison.Ordinal))
            {
                normalized.Add("--graphics");
                normalized.Add(arg["--graphics=".Length..]);
            }
            else normalized.Add(arg == "--project-path" ? "--project" : arg);
        }
        args = normalized.ToArray();
        int index = CommandIndex(args);
        if (index < 0) return args;
        if (SceneCli.Expand(args, index) is { } sceneCommand) return sceneCommand;
        string verb = args[index];
        string? next = args.ElementAtOrDefault(index + 1);
        string? third = args.ElementAtOrDefault(index + 2);
        bool positional = next != null && !next.StartsWith('-');
        bool thirdPositional = third != null && !third.StartsWith('-');
        string[] expanded = verb switch
        {
            "open" or "create" or "close" or "info" => ["project", verb],
            "projects" => ["project"],
            "status" or "attach" or "wait" or "restart" or "logs" or "screenshot" => ["editor", verb],
            "play" when next is not ("enter" or "exit") => ["play", "enter"],
            "stop" => ["play", "exit"],
            "command" when positional => ["tool", "call"],
            "command" or "list" => ["tool", "list"],
            "harness" when string.Equals(next, "pack", StringComparison.OrdinalIgnoreCase) && thirdPositional => ["harness-pack-" + third!.ToLowerInvariant()],
            "harness" when positional => ["harness-" + next],
            _ => [verb]
        };
        int skip = verb == "harness" && string.Equals(next, "pack", StringComparison.OrdinalIgnoreCase) && thirdPositional ? 3
            : verb == "harness" && positional ? 2 : 1;
        string[] result = [.. args[..index], .. expanded, .. args[(index + skip)..]];
        if (expanded[0] is "project" or "editor" or "play")
        {
            // A path after options is still a target. Never silently fall back to the
            // current directory when the caller named another project.
            int pathIndex = -1;
            for (int i = index + 2; i < result.Length; i++)
            {
                if (result[i] is "--open" or "--focus" or "--headless" or "--dry-run" or "--json") continue;
                if (result[i].StartsWith('-'))
                {
                    if (result[i] is not ("--project" or "-p" or "--under" or "--edition" or "--engine-root" or
                        "--editor" or "--graphics" or "--wait" or "--state" or "--if-dirty" or "--editor-mode" or
                        "--timeout" or "--idempotency-key" or "--intent" or "--args" or "--args-file"))
                        throw new EditorFailure(AiError.Codes.InvalidArguments, "parse", $"Unknown option '{result[i]}'. See xengine --help.");
                    if (++i >= result.Length || result[i].StartsWith("--"))
                        throw new EditorFailure(AiError.Codes.InvalidArguments, "parse", $"Missing value for {result[i - 1]}.");
                    continue;
                }
                if (pathIndex >= 0) throw new EditorFailure(AiError.Codes.InvalidArguments, "parse", "Specify a single project path.");
                pathIndex = i;
            }
            if (pathIndex >= 0)
            {
                string option = result[index + 1] == "list" ? "--under" : "--project";
                result = [.. result[..pathIndex], option, .. result[pathIndex..]];
            }
        }
        if (verb == "command" && positional && result.Length > index + 3 && !result[index + 3].StartsWith('-'))
            result = [.. result[..(index + 3)], "--args", .. result[(index + 3)..]];
        return result;
    }

    public static int CommandIndex(IReadOnlyList<string> args)
    {
        for (int index = 0; index < args.Count; ++index)
        {
            // Skip the --project/-p, --edition and --engine-root values (consumed by their
            // respective parsers, never a command).
            if (string.Equals(args[index], "--project", StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[index], "-p", StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[index], "--edition", StringComparison.OrdinalIgnoreCase)
                || args[index] is "--editor" or "--graphics" or "--wait" or "--state" or "--timeout" or "--editor-mode"
                || string.Equals(args[index], "--engine-root", StringComparison.OrdinalIgnoreCase))
            {
                ++index;
                continue;
            }

            if (args[index].StartsWith("-", StringComparison.Ordinal))
            {
                continue;
            }

            return index;
        }
        return -1;
    }

    public static HostCommand Parse(IReadOnlyList<string> args)
    {
        int index = CommandIndex(args);
        if (index >= 0)
        {
            return args[index].ToLowerInvariant() switch
            {
                "project" or "tool" or "play" or "editor" => HostCommand.EditorCli,
                "serve" => HostCommand.Serve,
                "health" => HostCommand.Health,
                "inspect" => HostCommand.Inspect,
                "capabilities" => HostCommand.Capabilities,
                "project-roots" => HostCommand.ProjectRoots,
                "doctor" => HostCommand.Doctor,
                "package-graph" => HostCommand.PackageGraph,
                "package-list" => HostCommand.PackageList,
                "package-add" => HostCommand.PackageAdd,
                "package-remove" => HostCommand.PackageRemove,
                "package-search" => HostCommand.PackageSearch,
                "package-info" => HostCommand.PackageInfo,
                "package-install" => HostCommand.PackageInstall,
                "package-update" => HostCommand.PackageUpdate,
                "package-publish" => HostCommand.PackagePublish,
                "config-export" => HostCommand.ConfigExport,
                "scene-list" => HostCommand.SceneList,
                "scene-create" => HostCommand.SceneCreate,
                "scene-hierarchy" => HostCommand.SceneHierarchy,
                "prefab-hierarchy" => HostCommand.PrefabHierarchy,
                "prefab-object-patch" => HostCommand.PrefabObjectPatch,
                "prefab-component-patch" => HostCommand.PrefabComponentPatch,
                "asset-search" => HostCommand.AssetSearch,
                "asset-inspect" => HostCommand.AssetInspect,
                "asset-subassets" => HostCommand.AssetSubassets,
                "asset-mesh-stats" => HostCommand.AssetMeshStats,
                "scene-collider-add" => HostCommand.SceneColliderAdd,
                "prefab-create" => HostCommand.PrefabCreate,
                "gen-submit" => HostCommand.GenSubmit,
                "gen-status" => HostCommand.GenStatus,
                "gen-fetch" => HostCommand.GenFetch,
                "gen-ensure-budget" => HostCommand.GenEnsureBudget,
                "character-wire" => HostCommand.CharacterWire,
                "sprite-slice" => HostCommand.SpriteSlice,
                "sprite-wire" => HostCommand.SpriteWire,
                "style-anchor-list" => HostCommand.StyleAnchorList,
                "style-anchor-upsert" => HostCommand.StyleAnchorUpsert,
                "gen-candidates" => HostCommand.GenCandidates,
                "gen-candidate-choose" => HostCommand.GenCandidateChoose,
                "gen-candidate-discard" => HostCommand.GenCandidateDiscard,
                "asset-import" => HostCommand.AssetImport,
                "asset-move" => HostCommand.AssetMove,
                "asset-delete" => HostCommand.AssetDelete,
                "asset-meta-inspect" => HostCommand.AssetMetaInspect,
                "asset-meta-patch" => HostCommand.AssetMetaPatch,
                "asset-refresh" or "editor-refresh" => HostCommand.AssetRefresh,
                "material-create" => HostCommand.MaterialCreate,
                "material-inspect" => HostCommand.MaterialInspect,
                "material-patch" => HostCommand.MaterialPatch,
                "project-settings-inspect" => HostCommand.ProjectSettingsInspect,
                "project-settings-patch" => HostCommand.ProjectSettingsPatch,
                "asset-data-inspect" => HostCommand.AssetDataInspect,
                "asset-data-patch" => HostCommand.AssetDataPatch,
                "volume-inspect" => HostCommand.VolumeInspect,
                "volume-patch" => HostCommand.VolumePatch,
                "shadergraph-inspect" => HostCommand.ShaderGraphInspect,
                "shadergraph-patch" => HostCommand.ShaderGraphPatch,
                "shadergraph-compile" => HostCommand.ShaderGraphCompile,
                "effectgraph-inspect" or "vfxgraph-inspect" => HostCommand.VfxGraphInspect,
                "effectgraph-patch" or "vfxgraph-patch" => HostCommand.VfxGraphPatch,
                "effectgraph-compile" or "vfxgraph-compile" => HostCommand.VfxGraphCompile,
                "effectgraph-nodes" or "vfxgraph-nodes" => HostCommand.VfxGraphNodes,
                "effectgraph-create" or "vfxgraph-create" => HostCommand.VfxGraphCreate,
                "xui-validate" => HostCommand.XuiValidate,
                "xui-inspect" => HostCommand.XuiInspect,
                "xui-patch" => HostCommand.XuiPatch,
                "xui-scaffold" => HostCommand.XuiScaffold,
                "xui-i18n-extract" => HostCommand.XuiI18nExtract,
                "psd-inspect" => HostCommand.PsdInspect,
                "psd-render" => HostCommand.PsdRender,
                "xui-from-psd" => HostCommand.XuiFromPsd,
                "pxl-validate" => HostCommand.PxlValidate,
                "pxl-render" => HostCommand.PxlRender,
                "scene-settings-query" => HostCommand.SceneSettingsQuery,
                "scene-settings-patch" => HostCommand.SceneSettingsPatch,
                "code-symbols" => HostCommand.CodeSymbols,
                "find-in-file" => HostCommand.FindInFile,
                "script-create" => HostCommand.ScriptCreate,
                "script-delete" => HostCommand.ScriptDelete,
                "script-apply-edits" => HostCommand.ScriptApplyEdits,
                "build" => HostCommand.BuildProject,
                "run-headless" => HostCommand.RunHeadless,
                "game-init" => HostCommand.GameInit,
                "game-inspect" => HostCommand.GameInspect,
                "game-assemble" => HostCommand.GameAssemble,
                "game-verify" => HostCommand.GameVerify,
                "game-package" => HostCommand.GamePackage,
                "game-capture" => HostCommand.GameCapture,
                "run-tests" => HostCommand.RunTests,
                "workflow-list" => HostCommand.WorkflowList,
                "workflow-run" => HostCommand.WorkflowRun,
                "spinegen-slice" => HostCommand.SpineGenSlice,
                "spinegen-fill" => HostCommand.SpineGenFill,
                "spinegen-rig" => HostCommand.SpineGenRig,
                "spinegen-skin" => HostCommand.SpineGenSkin,
                "spinegen-animate" => HostCommand.SpineGenAnimate,
                "scene-object-patch" => HostCommand.SceneObjectPatch,
                "scene-object-create" => HostCommand.SceneObjectCreate,
                "scene-object-delete" => HostCommand.SceneObjectDelete,
                "scene-component-add" => HostCommand.SceneComponentAdd,
                "animator-component-add" => HostCommand.AnimatorComponentAdd,
                "animator-inspect" => HostCommand.AnimatorInspect,
                "animator-validate" => HostCommand.AnimatorValidate,
                "animator-state-create" => HostCommand.AnimatorStateCreate,
                "animator-state-patch" => HostCommand.AnimatorStatePatch,
                "animator-state-delete" => HostCommand.AnimatorStateDelete,
                "animator-transition-create" => HostCommand.AnimatorTransitionCreate,
                "animator-transition-patch" => HostCommand.AnimatorTransitionPatch,
                "animator-transition-delete" => HostCommand.AnimatorTransitionDelete,
                "animator-transition-reorder" => HostCommand.AnimatorTransitionReorder,
                "animator-parameter-add" => HostCommand.AnimatorParameterAdd,
                "animator-parameter-remove" => HostCommand.AnimatorParameterRemove,
                "animator-layer-add" => HostCommand.AnimatorLayerAdd,
                "animator-layer-patch" => HostCommand.AnimatorLayerPatch,
                "animator-statemachine-create" => HostCommand.AnimatorStateMachineCreate,
                "animator-statemachine-delete" => HostCommand.AnimatorStateMachineDelete,
                "animator-statemachine-move" => HostCommand.AnimatorStateMachineMove,
                "clip-inspect" => HostCommand.ClipInspect,
                "clip-retarget" => HostCommand.ClipRetarget,
                "clip-patch" => HostCommand.ClipPatch,
                "clip-curve-patch" => HostCommand.ClipCurvePatch,
                "clip-event-add" => HostCommand.ClipEventAdd,
                "clip-event-patch" => HostCommand.ClipEventPatch,
                "clip-event-remove" => HostCommand.ClipEventRemove,
                "blendtree-inspect" => HostCommand.BlendTreeInspect,
                "blendtree-patch" => HostCommand.BlendTreePatch,
                "overridecontroller-inspect" => HostCommand.OverrideControllerInspect,
                "overridecontroller-patch" => HostCommand.OverrideControllerPatch,
                "avatarmask-inspect" => HostCommand.AvatarMaskInspect,
                "avatarmask-patch" => HostCommand.AvatarMaskPatch,
                "nav-inspect" => HostCommand.NavInspect,
                "nav-query-path" => HostCommand.NavQueryPath,
                "nav-export" => HostCommand.NavExport,
                "nav-settings-patch" => HostCommand.NavSettingsPatch,
                "scene-component-remove" => HostCommand.SceneComponentRemove,
                "scene-component-patch" => HostCommand.SceneComponentPatch,
                "journal-query" => HostCommand.JournalQuery,
                "operation-get" => HostCommand.OperationGet,
                // operation-cancel intentionally absent (P1-1): not implemented, removed to avoid
                // advertising a capability the Host can't honor.
                "call" => HostCommand.Call,
                "harness-install" => HostCommand.HarnessInstall,
                "harness-status" => HostCommand.HarnessStatus,
                "harness-upgrade" => HostCommand.HarnessUpgrade,
                "harness-pack-list" => HostCommand.HarnessPackList,
                "harness-pack-enable" => HostCommand.HarnessPackEnable,
                "harness-pack-disable" => HostCommand.HarnessPackDisable,
                "cli" or "cli-install" or "cli-status" or "cli-uninstall" => HostCommand.CliManage,
                "unity-scan" => HostCommand.UnityScan,
                "unity-map-packages" => HostCommand.UnityMapPackages,
                "unity-audit-code" => HostCommand.UnityAuditCode,
                "unity-inspect" => HostCommand.UnityInspect,
                "unity-migrate-settings" => HostCommand.UnityMigrateSettings,
                "unity-convert-pipeline" => HostCommand.UnityConvertPipeline,
                "unity-import-raw" => HostCommand.UnityImportRaw,
                "unity-convert-materials" => HostCommand.UnityConvertMaterials,
                "unity-convert-clips" => HostCommand.UnityConvertClips,
                "unity-convert-controllers" => HostCommand.UnityConvertControllers,
                "unity-convert-prefabs" => HostCommand.UnityConvertPrefabs,
                "unity-convert-scenes" => HostCommand.UnityConvertScenes,
                "unity-rebind-scripts" => HostCommand.UnityRebindScripts,
                "unity-verify" => HostCommand.UnityVerify,
                "three-authoring" => HostCommand.ThreeAuthoring,
                _ => throw new ArgumentException($"Unknown xengine command: {args[index]}"),
            };
        }

        // No command = run as MCP stdio server (so `dotnet xengine-cli.dll --project X` serves).
        return HostCommand.Serve;
    }
}
