using System;

namespace XEngine.Editor.Build;

public class BuildResult
{
    public bool Success { get; set; }
    public bool Canceled { get; internal set; }
    public string OutputPath { get; set; } = "";
    // Relative to the final folder, even after staging or switching profiles during a build.
    internal string? RelativeExecutablePath { get; init; }
    public string Log { get; set; } = "";
    /// <summary>Path to the latest player build transcript, or null if it could not be saved.</summary>
    public string? LogPath { get; internal set; }
    public string Errors { get; set; } = "";
    public TimeSpan Duration { get; set; }
    public int AssetCount { get; set; }
    /// <summary>Unified structured build report captured during this build.</summary>
    public BuildReport? Report { get; set; }
}
