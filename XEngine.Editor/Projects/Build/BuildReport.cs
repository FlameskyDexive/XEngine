// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build;

/// <summary>Final outcome recorded in <see cref="BuildSummary"/>.</summary>
public enum BuildOutcome
{
    Unknown = 0,
    Succeeded = 1,
    Failed = 2,
    Cancelled = 3,
}

/// <summary>High-level summary of a player build.</summary>
public sealed class BuildSummary
{
    public BuildTarget Target { get; set; } = BuildTarget.Windows;
    public string PipelineId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ProfileName { get; set; } = string.Empty;
    public string ProjectPath { get; set; } = string.Empty;
    public string OutputPath { get; set; } = string.Empty;
    public BuildOutcome Result { get; set; } = BuildOutcome.Unknown;
    public DateTimeOffset BuildStartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset BuildEndedAtUtc { get; set; }
    public double TotalTimeSeconds { get; set; }
    public long TotalSizeBytes { get; set; }
    public int TotalWarnings { get; set; }
    public int TotalErrors { get; set; }
    public int AssetCount { get; set; }
    public bool IsDevelopment { get; set; }
}

/// <summary>One timed phase executed during a player build.</summary>
public sealed class BuildStep
{
    public string Name { get; set; } = string.Empty;
    public int Depth { get; set; }
    public double DurationMs { get; set; }
    public List<BuildReportMessage> Messages { get; set; } = new();
}

/// <summary>Severity of a structured message inside a <see cref="BuildReport"/>.</summary>
public enum BuildMessageSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>Structured log message captured during a build step.</summary>
public sealed class BuildReportMessage
{
    public BuildMessageSeverity Severity { get; set; }
    public string Content { get; set; } = string.Empty;
}

/// <summary>One output file produced by a build.</summary>
public sealed class BuildFile
{
    public string RelativePath { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
}

/// <summary>One packed asset accounted for in the build output.</summary>
public sealed class PackedAssetInfo
{
    public Guid AssetGuid { get; set; }
    public string SourceAssetPath { get; set; } = string.Empty;
    public string AssetType { get; set; } = string.Empty;
    public long PackedSizeBytes { get; set; }
    public string Container { get; set; } = string.Empty;
}

/// <summary>Summary of scenes, objects, shaders, and assemblies stripped during the build.</summary>
public sealed class BuildStrippingInfo
{
    public int ProcessedSceneCount { get; set; }
    public int StrippedEditorOnlyGameObjects { get; set; }
    public int StrippedEditorOnlyComponents { get; set; }
    public int ShaderVariantsCollected { get; set; }
    public int ShaderVariantsStripped { get; set; }
    public int FilteredAssembliesCount { get; set; }
    public List<string> StrippedAssemblyNames { get; set; } = new();
    public List<string> StrippedShaderReasons { get; set; } = new();
}

/// <summary>
/// Unified cross-platform player build report shared by all build hooks
/// (<see cref="IPreprocessBuildWithReport"/>, <see cref="IProcessSceneWithReport"/>,
/// <see cref="IPostprocessBuildWithReport"/>) and persisted to
/// <c>Library/LastBuild.buildreport</c>.
/// </summary>
public sealed class BuildReport
{
    public const int SchemaVersion = 1;
    public const string DefaultRelativePath = "Library/LastBuild.buildreport";

    public int Version { get; set; } = SchemaVersion;
    public BuildSummary Summary { get; set; } = new();
    public List<BuildStep> Steps { get; set; } = new();
    public List<BuildFile> Files { get; set; } = new();
    public List<PackedAssetInfo> PackedAssets { get; set; } = new();
    public BuildStrippingInfo Stripping { get; set; } = new();
    public List<BuildReportMessage> Messages { get; set; } = new();

    /// <summary>Transient cross-hook key/value bag (not serialized to disk).</summary>
    [JsonIgnore]
    public Dictionary<string, string> UserData { get; } = new(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public IDisposable BeginStep(string name, int depth = 0) => new StepTimer(this, name, depth);

    public void AddMessage(BuildMessageSeverity severity, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Messages.Add(new BuildReportMessage { Severity = severity, Content = message });
        if (severity == BuildMessageSeverity.Warning) Summary.TotalWarnings++;
        else if (severity == BuildMessageSeverity.Error) Summary.TotalErrors++;
    }

    public static BuildTarget ResolveTarget(string? pipelineId)
    {
        if (string.IsNullOrWhiteSpace(pipelineId)) return BuildTarget.Windows;
        string id = pipelineId.Trim().ToLowerInvariant();
        if (id.Contains("android")) return BuildTarget.Android;
        if (id.Contains("ios")) return BuildTarget.iOS;
        if (id.Contains("harmony") || id.Contains("ohos")) return BuildTarget.HarmonyOS;
        if (id.Contains("web") || id.Contains("minigame")) return BuildTarget.Web;
        if (id.Contains("linux")) return BuildTarget.Linux;
        if (id.Contains("mac") || id.Contains("osx")) return BuildTarget.MacOS;
        return OperatingSystem.IsMacOS() ? BuildTarget.MacOS
            : OperatingSystem.IsLinux() ? BuildTarget.Linux
            : BuildTarget.Windows;
    }

    /// <summary>Scans <see cref="BuildSummary.OutputPath"/> and populates <see cref="Files"/> and total byte size.</summary>
    public void ScanOutputDirectory()
    {
        Files.Clear();
        Summary.TotalSizeBytes = 0;
        string outPath = Summary.OutputPath;
        if (string.IsNullOrWhiteSpace(outPath)) return;

        if (File.Exists(outPath))
        {
            var fi = new FileInfo(outPath);
            Files.Add(new BuildFile { RelativePath = fi.Name, Role = ClassifyFileRole(fi.Name), SizeBytes = fi.Length });
            Summary.TotalSizeBytes = fi.Length;
            return;
        }

        if (!Directory.Exists(outPath)) return;

        long total = 0;
        foreach (string file in Directory.EnumerateFiles(outPath, "*", SearchOption.AllDirectories))
        {
            try
            {
                var fi = new FileInfo(file);
                string rel = Path.GetRelativePath(outPath, file).Replace('\\', '/');
                Files.Add(new BuildFile { RelativePath = rel, Role = ClassifyFileRole(rel), SizeBytes = fi.Length });
                total += fi.Length;
            }
            catch { }
        }
        Files.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
        Summary.TotalSizeBytes = total;
    }

    public static string ClassifyFileRole(string relativePath)
    {
        string ext = Path.GetExtension(relativePath).ToLowerInvariant();
        return ext switch
        {
            ".exe" or ".app" or ".so" or ".dylib" or ".wasm" or ".apk" or ".aab" or ".ipa" or ".hap" => "Executable/Package",
            ".dll" or ".pdb" => "Managed Assembly",
            ".asset" or ".xenginepak" or ".bundle" => "Packed Assets",
            ".xshaderpack" or ".xshader" or ".spv" or ".metallib" => "Shaders",
            ".json" or ".yaml" or ".plist" or ".xml" or ".manifest" => "Metadata/Config",
            ".png" or ".jpg" or ".ktx2" or ".astc" => "Texture/Icon",
            _ => "Data",
        };
    }

    public static string GetDefaultLibraryPath(string projectPath) =>
        Path.Combine(projectPath, DefaultRelativePath);

    public static string GetHistoryDirectory(string projectPath) =>
        Path.Combine(projectPath, "Library", "BuildReports");

    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(this, s_jsonOptions);
        File.WriteAllText(path, json);
    }

    public string SaveToProjectLibrary(string projectPath)
    {
        string path = GetDefaultLibraryPath(projectPath);
        Save(path);

        try
        {
            string historyDir = GetHistoryDirectory(projectPath);
            Directory.CreateDirectory(historyDir);
            string stamp = (Summary.BuildStartedAtUtc == default ? DateTimeOffset.UtcNow : Summary.BuildStartedAtUtc)
                .ToUniversalTime().ToString("yyyyMMdd-HHmmss");
            string targetTag = Summary.Target.ToString().ToLowerInvariant();
            string historyFile = Path.Combine(historyDir, $"build-{targetTag}-{stamp}.buildreport");
            Save(historyFile);
            PruneHistoryDirectory(historyDir, maxFiles: 20);
        }
        catch { }

        return path;
    }

    private static void PruneHistoryDirectory(string historyDir, int maxFiles)
    {
        string[] files = Directory.GetFiles(historyDir, "*.buildreport");
        if (files.Length <= maxFiles) return;
        Array.Sort(files, static (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
        for (int i = maxFiles; i < files.Length; i++)
        {
            try { File.Delete(files[i]); } catch { }
        }
    }

    /// <summary>Loads recent project build reports (newest first) from <c>Library/LastBuild.buildreport</c> and <c>Library/BuildReports/</c>.</summary>
    public static List<BuildReport> LoadHistory(string projectPath, int maxCount = 20)
    {
        var list = new List<BuildReport>();
        if (string.IsNullOrWhiteSpace(projectPath)) return list;

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        void TryAdd(string filePath)
        {
            BuildReport? r = TryLoad(filePath);
            if (r == null) return;
            string key = $"{r.Summary.BuildStartedAtUtc.UtcTicks}:{r.Summary.Target}:{r.Summary.TotalSizeBytes}:{r.Summary.OutputPath}";
            if (seenKeys.Add(key))
                list.Add(r);
        }

        TryAdd(GetDefaultLibraryPath(projectPath));
        string historyDir = GetHistoryDirectory(projectPath);
        if (Directory.Exists(historyDir))
        {
            string[] files = Directory.GetFiles(historyDir, "*.buildreport");
            Array.Sort(files, static (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
            for (int i = 0; i < files.Length && list.Count < maxCount; i++)
                TryAdd(files[i]);
        }

        list.Sort(static (a, b) => b.Summary.BuildStartedAtUtc.CompareTo(a.Summary.BuildStartedAtUtc));
        return list;
    }

    /// <summary>Aggregates <see cref="Files"/> by <see cref="BuildFile.Role"/>, sorted descending by size.</summary>
    public List<BuildRoleBreakdown> GetRoleBreakdown()
    {
        var map = new Dictionary<string, (long Bytes, int Count)>(StringComparer.Ordinal);
        for (int i = 0; i < Files.Count; i++)
        {
            BuildFile f = Files[i];
            string role = string.IsNullOrEmpty(f.Role) ? ClassifyFileRole(f.RelativePath) : f.Role;
            map.TryGetValue(role, out var cur);
            map[role] = (cur.Bytes + f.SizeBytes, cur.Count + 1);
        }

        var result = new List<BuildRoleBreakdown>(map.Count);
        foreach (var kv in map)
            result.Add(new BuildRoleBreakdown(kv.Key, kv.Value.Bytes, kv.Value.Count));
        result.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
        return result;
    }

    public static BuildReport? TryLoad(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<BuildReport>(json, s_jsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private sealed class StepTimer : IDisposable
    {
        private readonly BuildReport _report;
        private readonly BuildStep _step;
        private readonly long _start;
        private bool _disposed;

        public StepTimer(BuildReport report, string name, int depth)
        {
            _report = report;
            _step = new BuildStep { Name = name, Depth = depth };
            _report.Steps.Add(_step);
            _start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _step.DurationMs = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        }
    }
}

public readonly record struct BuildRoleBreakdown(string Role, long SizeBytes, int FileCount);

public readonly record struct BuildFileDelta(
    string RelativePath,
    string Role,
    long BaselineBytes,
    long CurrentBytes,
    long DeltaBytes,
    bool IsAdded,
    bool IsRemoved);

public readonly record struct BuildAssetDelta(
    Guid AssetGuid,
    string SourceAssetPath,
    string AssetType,
    long BaselineBytes,
    long CurrentBytes,
    long DeltaBytes,
    bool IsAdded,
    bool IsRemoved);

public readonly record struct BuildStepDelta(
    string Name,
    double BaselineMs,
    double CurrentMs,
    double DeltaMs);

/// <summary>Structured A/B comparison between two <see cref="BuildReport"/> snapshots.</summary>
public sealed class BuildReportDiff
{
    public string BaselineLabel { get; init; } = string.Empty;
    public string CurrentLabel { get; init; } = string.Empty;
    public long BaselineTotalBytes { get; init; }
    public long CurrentTotalBytes { get; init; }
    public long DeltaTotalBytes => CurrentTotalBytes - BaselineTotalBytes;
    public double BaselineTotalSeconds { get; init; }
    public double CurrentTotalSeconds { get; init; }
    public double DeltaTotalSeconds => CurrentTotalSeconds - BaselineTotalSeconds;
    public int DeltaAssetCount { get; init; }
    public int DeltaShaderVariantsStripped { get; init; }
    public int DeltaEditorOnlyStripped { get; init; }
    public BuildFileDelta[] FileDeltas { get; init; } = Array.Empty<BuildFileDelta>();
    public BuildAssetDelta[] AssetDeltas { get; init; } = Array.Empty<BuildAssetDelta>();
    public BuildStepDelta[] StepDeltas { get; init; } = Array.Empty<BuildStepDelta>();

    public static BuildReportDiff Compare(BuildReport baseline, BuildReport current)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);

        // Compare output files
        var baseFiles = new Dictionary<string, BuildFile>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < baseline.Files.Count; i++)
            baseFiles[baseline.Files[i].RelativePath] = baseline.Files[i];

        var curFiles = new Dictionary<string, BuildFile>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < current.Files.Count; i++)
            curFiles[current.Files[i].RelativePath] = current.Files[i];

        var fileDeltas = new List<BuildFileDelta>();
        foreach (var kv in curFiles)
        {
            if (baseFiles.TryGetValue(kv.Key, out BuildFile? bf))
            {
                long delta = kv.Value.SizeBytes - bf.SizeBytes;
                if (delta != 0)
                    fileDeltas.Add(new BuildFileDelta(kv.Key, kv.Value.Role, bf.SizeBytes, kv.Value.SizeBytes, delta, false, false));
            }
            else
            {
                fileDeltas.Add(new BuildFileDelta(kv.Key, kv.Value.Role, 0, kv.Value.SizeBytes, kv.Value.SizeBytes, true, false));
            }
        }
        foreach (var kv in baseFiles)
        {
            if (!curFiles.ContainsKey(kv.Key))
                fileDeltas.Add(new BuildFileDelta(kv.Key, kv.Value.Role, kv.Value.SizeBytes, 0, -kv.Value.SizeBytes, false, true));
        }
        fileDeltas.Sort(static (a, b) => Math.Abs(b.DeltaBytes).CompareTo(Math.Abs(a.DeltaBytes)));

        // Compare packed assets (keyed by GUID when non-empty, else source path)
        static string AssetKey(PackedAssetInfo a) =>
            a.AssetGuid != Guid.Empty ? a.AssetGuid.ToString("N") : a.SourceAssetPath;

        var baseAssets = new Dictionary<string, PackedAssetInfo>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < baseline.PackedAssets.Count; i++)
            baseAssets[AssetKey(baseline.PackedAssets[i])] = baseline.PackedAssets[i];

        var curAssets = new Dictionary<string, PackedAssetInfo>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < current.PackedAssets.Count; i++)
            curAssets[AssetKey(current.PackedAssets[i])] = current.PackedAssets[i];

        var assetDeltas = new List<BuildAssetDelta>();
        foreach (var kv in curAssets)
        {
            if (baseAssets.TryGetValue(kv.Key, out PackedAssetInfo? ba))
            {
                long delta = kv.Value.PackedSizeBytes - ba.PackedSizeBytes;
                if (delta != 0)
                    assetDeltas.Add(new BuildAssetDelta(kv.Value.AssetGuid, kv.Value.SourceAssetPath, kv.Value.AssetType, ba.PackedSizeBytes, kv.Value.PackedSizeBytes, delta, false, false));
            }
            else
            {
                assetDeltas.Add(new BuildAssetDelta(kv.Value.AssetGuid, kv.Value.SourceAssetPath, kv.Value.AssetType, 0, kv.Value.PackedSizeBytes, kv.Value.PackedSizeBytes, true, false));
            }
        }
        foreach (var kv in baseAssets)
        {
            if (!curAssets.ContainsKey(kv.Key))
                assetDeltas.Add(new BuildAssetDelta(kv.Value.AssetGuid, kv.Value.SourceAssetPath, kv.Value.AssetType, kv.Value.PackedSizeBytes, 0, -kv.Value.PackedSizeBytes, false, true));
        }
        assetDeltas.Sort(static (a, b) => Math.Abs(b.DeltaBytes).CompareTo(Math.Abs(a.DeltaBytes)));

        // Compare build step timings
        var baseSteps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < baseline.Steps.Count; i++)
        {
            BuildStep st = baseline.Steps[i];
            baseSteps.TryGetValue(st.Name, out double prev);
            baseSteps[st.Name] = prev + st.DurationMs;
        }
        var curSteps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < current.Steps.Count; i++)
        {
            BuildStep st = current.Steps[i];
            curSteps.TryGetValue(st.Name, out double prev);
            curSteps[st.Name] = prev + st.DurationMs;
        }
        var stepDeltas = new List<BuildStepDelta>();
        foreach (var kv in curSteps)
        {
            baseSteps.TryGetValue(kv.Key, out double bms);
            stepDeltas.Add(new BuildStepDelta(kv.Key, bms, kv.Value, kv.Value - bms));
        }
        foreach (var kv in baseSteps)
        {
            if (!curSteps.ContainsKey(kv.Key))
                stepDeltas.Add(new BuildStepDelta(kv.Key, kv.Value, 0, -kv.Value));
        }
        stepDeltas.Sort(static (a, b) => Math.Abs(b.DeltaMs).CompareTo(Math.Abs(a.DeltaMs)));

        static string MakeLabel(BuildReport r) =>
            $"{r.Summary.Target} · {r.Summary.ProfileName} ({r.Summary.BuildStartedAtUtc.ToLocalTime():MM-dd HH:mm})";

        return new BuildReportDiff
        {
            BaselineLabel = MakeLabel(baseline),
            CurrentLabel = MakeLabel(current),
            BaselineTotalBytes = baseline.Summary.TotalSizeBytes,
            CurrentTotalBytes = current.Summary.TotalSizeBytes,
            BaselineTotalSeconds = baseline.Summary.TotalTimeSeconds,
            CurrentTotalSeconds = current.Summary.TotalTimeSeconds,
            DeltaAssetCount = current.Summary.AssetCount - baseline.Summary.AssetCount,
            DeltaShaderVariantsStripped = current.Stripping.ShaderVariantsStripped - baseline.Stripping.ShaderVariantsStripped,
            DeltaEditorOnlyStripped = (current.Stripping.StrippedEditorOnlyGameObjects + current.Stripping.StrippedEditorOnlyComponents)
                - (baseline.Stripping.StrippedEditorOnlyGameObjects + baseline.Stripping.StrippedEditorOnlyComponents),
            FileDeltas = fileDeltas.ToArray(),
            AssetDeltas = assetDeltas.ToArray(),
            StepDeltas = stepDeltas.ToArray(),
        };
    }
}
