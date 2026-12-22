using System.Text.Json;

namespace XEngine.Ai.Protocol;

/// <summary>Stable project brief consumed by the high-level AI game pipeline.</summary>
public sealed record GameBriefManifest(
    int SchemaVersion,
    string Name,
    string Dimension,
    string Brief,
    string EntryScene,
    IReadOnlyList<GameControlBinding> Controls,
    IReadOnlyList<GameAssetRequest> Assets,
    GameBuildSettings Build,
    GameCaptureSettings Capture,
    GameAcceptanceSettings Acceptance,
    string ManifestHash,
    DateTimeOffset UpdatedAtUtc)
{
    /// <summary>Manifest format/display version carried into packages and evidence.</summary>
    public string Version { get; init; } = "1.0.0";
    /// <summary>Short gameplay outcome used by agents when authoring the slice.</summary>
    public string GameplayGoal { get; init; } = Brief;
    /// <summary>Journal entry count at the start and end of the last assembly.</summary>
    public int JournalStart { get; init; }
    public int JournalEnd { get; init; }
}

public sealed record GameControlBinding(
    string Id,
    string Device,
    string Binding,
    string Action);

public sealed record GameAssetRequest(
    string Id,
    string Kind,
    string Prompt,
    string Provider = "mock",
    string? Model = null,
    int? Seed = null,
    string? AssetPath = null,
    string? DisplaySize = null,
    string? Source = null,
    double? Cost = null,
    bool Required = true);

public sealed record GameBuildSettings(
    string Platform = "desktop",
    string? Profile = null,
    string? OutputDirectory = null);

public sealed record GameCaptureSettings(
    int Width = 1280,
    int Height = 720,
    int Fps = 30,
    int Frames = 90,
    string? OutputDirectory = null,
    string? InputScriptPath = null,
    bool EncodeVideo = false,
    bool RequireVideo = false,
    int? Seed = null);

public sealed record GameAcceptanceSettings(
    double MaxFrameTimeP95Ms = 33,
    int MaxDrawCalls = 1500,
    long MaxTriangles = 500000,
    long MaxManagedMemoryBytes = 0,
    IReadOnlyList<string>? RequiredLogMarkers = null,
    IReadOnlyList<string>? ForbiddenLogPatterns = null,
    bool RequireJournal = true,
    IReadOnlyList<string>? RequiredAssertions = null);

public sealed record GameManifestResult(
    bool Succeeded,
    string ManifestPath,
    GameBriefManifest Manifest,
    bool Changed,
    string? Error);

public sealed record GameAssemblyResult(
    bool Succeeded,
    GameBriefManifest Manifest,
    IReadOnlyList<string> PlannedAssets,
    IReadOnlyList<string> MissingAssets,
    IReadOnlyList<string> Warnings,
    string? Error);

public sealed record GameAcceptanceGate(
    string Name,
    bool Passed,
    string Actual,
    string Budget,
    string? Error = null);

public sealed record GameAcceptanceReport(
    string RunId,
    bool Succeeded,
    string ManifestHash,
    string EvidenceDirectory,
    IReadOnlyList<GameAcceptanceGate> Gates,
    IReadOnlyList<string> Artifacts,
    DateTimeOffset CreatedAtUtc,
    string? Error = null,
    ProcessRunResult? BuildResult = null,
    ProcessRunResult? HeadlessResult = null,
    CaptureResult? CaptureResult = null,
    IReadOnlyDictionary<string, string>? RuntimeLogs = null,
    IReadOnlyDictionary<string, string>? AssetHashes = null,
    GamePerformanceMetrics? Metrics = null,
    int JournalEntries = 0);

public sealed record GamePerformanceMetrics(
    double CpuFrameTimeP95Ms,
    int DrawCalls,
    long Triangles,
    long ManagedMemoryBytes,
    long ProcessPrivateMemoryBytes,
    double GpuFrameTimeMs,
    string Backend,
    int Width,
    int Height,
    bool Sampled);

public sealed record GamePackageResult(
    bool Succeeded,
    string OutputPath,
    string ManifestHash,
    IReadOnlyList<string> IncludedArtifacts,
    string? Error = null);

public sealed record CaptureResult(
    bool Succeeded,
    string OutputDirectory,
    int RequestedFrames,
    int CapturedFrames,
    int Width,
    int Height,
    int Fps,
    string? VideoPath,
    string VideoStatus,
    IReadOnlyList<string> FramePaths,
    string? Error = null,
    string? FirstFrameHash = null,
    string? LastFrameHash = null);

public sealed record GameManifestDocument(
    int SchemaVersion,
    string Name,
    string Dimension,
    string Brief,
    string EntryScene,
    IReadOnlyList<GameControlBinding>? Controls = null,
    IReadOnlyList<GameAssetRequest>? Assets = null,
    GameBuildSettings? Build = null,
    GameCaptureSettings? Capture = null,
    GameAcceptanceSettings? Acceptance = null);
