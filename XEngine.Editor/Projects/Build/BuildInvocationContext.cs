// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Build.PlatformCache;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build;

/// <summary>
/// Immutable per-invocation build context carrying an explicit target <see cref="BuildProfile"/>
/// and <see cref="BuildTarget"/>. Allows packaging any platform directly without mutating
/// <see cref="BuildSettings.ActiveProfileGuid"/> or triggering editor script recompilation.
/// </summary>
public sealed class BuildInvocationContext
{
    public required Project Project { get; init; }
    public required BuildSettings Settings { get; init; }
    public BuildProfile? Profile { get; init; }
    public required string PipelineId { get; init; }
    public required BuildTarget TargetPlatform { get; init; }
    public required ResolvedBuildOptions Options { get; init; }
    public string? OutputDirectoryOverride { get; init; }
    public PlatformCacheTargetSpec? CacheSpec { get; init; }
    public PlatformArtifactStore? CacheStore { get; init; }

    /// <summary>
    /// Resolve the concrete <see cref="PlatformBuildProfile"/> for <paramref name="pipelineType"/>
    /// from the explicit target <see cref="Profile"/>, falling back to legacy
    /// <see cref="BuildSettings.PlatformProfiles"/> rather than global <c>ActiveProfileGuid</c>.
    /// </summary>
    public T GetPlatformProfile<T>(Type pipelineType) where T : PlatformBuildProfile
    {
        if (Profile?.PlatformSettings is T fromTarget && fromTarget.GetPipelineType() == pipelineType)
            return fromTarget;

        return Settings.GetProfileFallback<T>(pipelineType);
    }

    public PlatformBuildProfile GetOrCreatePlatformProfile(Type pipelineType)
    {
        if (Profile?.PlatformSettings is { } fromTarget && fromTarget.GetPipelineType() == pipelineType)
            return fromTarget;

        return Settings.GetOrCreateProfileFallback(pipelineType);
    }

    public bool CompressMeshVertexData => BuildMeshVertexCompression.IsEnabled(Profile);

    // Preserve the exact options confirmed by the user, including a non-active profile.
    internal BuildInvocationContext WithOutputDirectory(string folder) => new()
    {
        Project = Project,
        Settings = Settings,
        Profile = Profile,
        PipelineId = PipelineId,
        TargetPlatform = TargetPlatform,
        Options = Options with { OutputDirectory = folder },
        OutputDirectoryOverride = folder,
        CacheSpec = CacheSpec,
        CacheStore = CacheStore,
    };

    public static BuildInvocationContext FromActive(
        Project project,
        BuildSettings settings,
        string? outputOverride = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(settings);

        BuildProfileHandle? active = BuildProfileRegistry.GetActive(settings);
        if (active != null)
            return FromProfile(project, settings, active.Value, outputOverride);

        string pipelineId = string.IsNullOrWhiteSpace(settings.ActivePipelineId)
            ? "xengine.desktop"
            : settings.ActivePipelineId;
        return FromPipeline(project, settings, pipelineId, outputOverride);
    }

    public static BuildInvocationContext FromProfile(
        Project project,
        BuildSettings settings,
        BuildProfileHandle targetProfile,
        string? outputOverride = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(settings);

        BuildProfile profile = targetProfile.Profile
            ?? throw new ArgumentException("Target build profile handle has no profile instance.", nameof(targetProfile));

        string pipelineId = string.IsNullOrWhiteSpace(profile.PipelineId)
            ? "xengine.desktop"
            : profile.PipelineId;
        PlatformCacheTargetSpec spec = PlatformCacheTargetSpec.FromProfile(targetProfile, settings);
        PlatformArtifactStore store = ResolveStore(project);

        return new BuildInvocationContext
        {
            Project = project,
            Settings = settings,
            Profile = profile,
            PipelineId = pipelineId,
            TargetPlatform = spec.TargetPlatform,
            Options = ResolvedBuildOptions.From(settings, profile, outputOverride),
            OutputDirectoryOverride = outputOverride,
            CacheSpec = spec,
            CacheStore = store,
        };
    }

    public static BuildInvocationContext FromPipeline(
        Project project,
        BuildSettings settings,
        string pipelineId,
        string? outputOverride = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(settings);

        string normalized = string.IsNullOrWhiteSpace(pipelineId) ? "xengine.desktop" : pipelineId;
        PlatformCacheTargetSpec spec = PlatformCacheTargetSpec.FromPipeline(normalized, settings, profile: null);
        PlatformArtifactStore store = ResolveStore(project);

        return new BuildInvocationContext
        {
            Project = project,
            Settings = settings,
            Profile = null,
            PipelineId = normalized,
            TargetPlatform = spec.TargetPlatform,
            Options = ResolvedBuildOptions.From(settings, profile: null, outputOverride),
            OutputDirectoryOverride = outputOverride,
            CacheSpec = spec,
            CacheStore = store,
        };
    }

    private static PlatformArtifactStore ResolveStore(Project project)
    {
        PlatformCacheManager? manager = PlatformCacheManager.Current;
        if (manager != null && string.Equals(manager.Project.RootPath, project.RootPath, StringComparison.OrdinalIgnoreCase))
            return manager.Store;
        return new PlatformArtifactStore(project.PlatformCachePath);
    }
}
