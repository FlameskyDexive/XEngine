namespace XEngine.Ai.Protocol;

// =====================================================================
//  Unity-to-XEngine Migration Protocol DTOs (shared by CLI, MCP, Workflows)
// =====================================================================

public sealed record UnityAssetInventory(
    int Models,
    int Textures,
    int Audio,
    int Fonts,
    int Materials,
    int AnimationClips,
    int AnimatorControllers,
    int Prefabs,
    int Scenes,
    int ScriptableObjects,
    int Shaders,
    int ShaderGraphs,
    int Scripts,
    int AssemblyDefinitions,
    int InputActions,
    int SpineAssets,
    int OtherFiles);

public sealed record UnityShaderSummary(
    string Name,
    string RelativePath,
    string UnityGuid,
    string Kind,
    int ReferencingMaterialCount);

public sealed record UnityLegacyFbxEntry(
    string RelativePath,
    string Format,
    int DetectedVersion,
    string Recommendation);

public sealed record UnityMigrationRisk(
    string Severity,
    string Code,
    string Message,
    string? RelativePath = null);

public sealed record UnityScanResult(
    string UnityProjectRoot,
    string? UnityVersion,
    string RenderPipeline,
    UnityAssetInventory Inventory,
    IReadOnlyList<UnityPackageMappingEntry> RecommendedPackages,
    IReadOnlyList<UnityShaderSummary> CustomShaders,
    IReadOnlyList<UnityLegacyFbxEntry> LegacyFbxFiles,
    IReadOnlyList<string> DetectedMiddleware,
    IReadOnlyList<UnityMigrationRisk> Risks,
    string? PlanPath,
    string? ShaderMapDraftPath);

public sealed record UnityPackageMappingEntry(
    string SourceId,
    string SourceVersion,
    string DetectionSource,
    string Status,
    string? TargetXEnginePackage,
    string? RecommendedSpecifier,
    string Strategy,
    bool Applied = false);

public sealed record UnityPackageMapResult(
    string UnityProjectRoot,
    string? TargetProjectRoot,
    bool DryRun,
    bool Applied,
    IReadOnlyList<UnityPackageMappingEntry> Mappings,
    string? ManifestOutputPath,
    IReadOnlyList<string> Warnings);

public sealed record UnityScriptAuditItem(
    string RelativePath,
    string Category,
    int LineCount,
    bool IsEditorScript,
    IReadOnlyList<string> DetectedApis,
    IReadOnlyList<string> SuggestedXEngineNamespaces,
    IReadOnlyList<string> ActionNotes);

public sealed record UnityShaderAuditItem(
    string RelativePath,
    string Kind,
    string UnityGuid,
    string PipelineStyle,
    IReadOnlyList<string> Notes);

public sealed record UnityCodeAuditResult(
    string UnityProjectRoot,
    int TotalScripts,
    int RuntimeScripts,
    int EditorScripts,
    int TotalShaders,
    IReadOnlyDictionary<string, int> CategoryCounts,
    IReadOnlyDictionary<string, int> ApiHitCounts,
    IReadOnlyList<UnityScriptAuditItem> Scripts,
    IReadOnlyList<UnityShaderAuditItem> Shaders,
    string? OutputPath);

public sealed record UnityYamlDocSummary(
    int ClassId,
    long FileId,
    bool IsStripped,
    string ClassName,
    string? Name,
    IReadOnlyList<string> TopKeys,
    IReadOnlyList<string> ReferencedUnityGuids);

public sealed record UnityYamlInspectResult(
    string FilePath,
    bool IsUnityYaml,
    int DocumentCount,
    bool Truncated,
    IReadOnlyList<UnityYamlDocSummary> Documents);

public sealed record UnitySettingsMigrationResult(
    string UnityProjectRoot,
    bool DryRun,
    IReadOnlyList<string> MigratedSections,
    IReadOnlyList<string> UpdatedFiles,
    IReadOnlyList<string> Warnings);

public sealed record UnityPipelineConversionResult(
    string UnityProjectRoot,
    string DetectedSourcePipeline,
    bool DryRun,
    string? PipelineAssetPath,
    string? PipelineGuid,
    string? RendererAssetPath,
    string? RendererGuid,
    IReadOnlyList<string> VolumeProfilePaths,
    IReadOnlyList<string> DetectedRendererFeatures,
    IReadOnlyList<string> AppliedAdjustments,
    IReadOnlyList<string> Warnings,
    string? ReportPath);

public sealed record UnityGuidMapEntry(
    string UnityGuid,
    string SourceRelPath,
    string DestRelPath,
    string XEngineGuid,
    string Kind,
    string Importer);

public sealed record UnityRawImportResult(
    string UnityProjectRoot,
    string DestinationRoot,
    bool DryRun,
    int FilesCopied,
    int FilesSkipped,
    int TexturesAligned,
    int SpritesSliced,
    int ModelsAligned,
    int ClipsWithEvents,
    int LegacyFbxCount,
    string GuidMapPath,
    string AnimEventsPath,
    IReadOnlyList<string> Warnings);

public sealed record UnityUnmappedShaderEntry(
    string UnityShaderGuid,
    string? ShaderName,
    string? SourcePath,
    int MaterialCount,
    IReadOnlyList<string> SampleMaterials);

public sealed record UnityMaterialConvertResult(
    string UnityProjectRoot,
    string DestinationRoot,
    bool DryRun,
    int MaterialsConverted,
    int MaterialsSkipped,
    int MappedToBuiltIn,
    int MappedToCustom,
    int FallbackToStandard,
    IReadOnlyList<UnityUnmappedShaderEntry> UnmappedShaders,
    string? UnmappedReportPath,
    IReadOnlyList<string> Warnings);

public sealed record UnityClipConvertResult(
    string UnityProjectRoot,
    string DestinationRoot,
    bool DryRun,
    int ClipsConverted,
    int ClipsSkipped,
    int TotalBoneCurves,
    int TotalFloatCurves,
    int TotalEvents,
    IReadOnlyList<string> Warnings);

public sealed record UnityControllerConvertResult(
    string UnityProjectRoot,
    string DestinationRoot,
    bool DryRun,
    int ControllersConverted,
    int ControllersSkipped,
    int TotalStates,
    int ResolvedMotions,
    int TotalTransitions,
    int TotalBlendTrees,
    int ValidationIssues,
    IReadOnlyList<string> Warnings);

public sealed record ModelPrefabMaterialOverride(
    string NodeName,
    IReadOnlyList<string> MaterialGuids);

public sealed record ModelPrefabExtraComponent(
    string TypeName,
    IReadOnlyDictionary<string, string> Fields);

public sealed record ModelPrefabChildAnchor(
    string Name,
    string? ParentNodeName,
    float[] LocalPosition,
    float[] LocalRotation,
    float[] LocalScale);

public sealed record ModelPrefabRecipe(
    string SourcePrefabRelPath,
    string SourceUnityGuid,
    string OutputPrefabRelPath,
    string ModelRelPath,
    string ModelXEngineGuid,
    string? AnimatorControllerGuid,
    bool ApplyRootMotion,
    IReadOnlyList<ModelPrefabMaterialOverride> MaterialOverrides,
    IReadOnlyList<ModelPrefabExtraComponent> ExtraComponents,
    IReadOnlyList<ModelPrefabChildAnchor> ChildAnchors);

public sealed record UnityPrefabConvertResult(
    string UnityProjectRoot,
    string DestinationRoot,
    bool DryRun,
    int DirectPrefabsConverted,
    int ModelBackedRecipesEmitted,
    int PrefabsSkipped,
    int ScriptBindingsRecorded,
    string? RecipesPath,
    string? ScriptBindingsPath,
    IReadOnlyList<string> Warnings);

public sealed record SceneScriptBindingEntry(
    string TargetAssetRelPath,
    string GameObjectIdentifier,
    string GameObjectName,
    string UnityScriptGuid,
    string? SourceScriptRelPath,
    string? ScriptClassName,
    IReadOnlyDictionary<string, string> SerializedFields,
    IReadOnlyDictionary<string, string> AssetGuidRefs);

public sealed record UnitySceneConvertResult(
    string UnityProjectRoot,
    string DestinationRoot,
    bool DryRun,
    int ScenesConverted,
    int TotalGameObjects,
    int TotalComponentsMapped,
    int ScriptBindingsRecorded,
    int ScriptableObjectsRecorded,
    string? ScriptBindingsPath,
    string? ScriptableObjectsPath,
    IReadOnlyList<string> Warnings);

public sealed record UnityScriptRebindResult(
    bool DryRun,
    int BindingsProcessed,
    int ComponentsRebound,
    int ScriptableObjectsGenerated,
    int UnresolvedScripts,
    IReadOnlyList<string> Warnings);

public sealed record UnityVerifyIssue(
    string Severity,
    string Code,
    string AssetPath,
    string Message);

public sealed record UnityVerifyResult(
    bool Passed,
    int AssetsScanned,
    int ErrorCount,
    int WarningCount,
    int DanglingGuidCount,
    int MissingScriptCount,
    int InvalidMaterialCount,
    int AnimatorIssueCount,
    int PendingScriptBindings,
    int PendingUnmappedShaders,
    IReadOnlyList<UnityVerifyIssue> Issues,
    string? ReportPath);
