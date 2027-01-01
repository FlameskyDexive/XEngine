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
        string path = Path.Combine(projectPath, DefaultRelativePath);
        Save(path);
        return path;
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
