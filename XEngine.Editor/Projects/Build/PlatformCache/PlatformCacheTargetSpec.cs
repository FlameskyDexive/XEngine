// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Text;

using XEngine.Editor.AssetBundles.PlatformVariants;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build.PlatformCache;

/// <summary>
/// Immutable description of a platform/profile cache slot. Two profiles with identical derived
/// import settings produce the same <see cref="EffectiveSettingsHash"/> so their blobs deduplicate
/// automatically inside <see cref="PlatformArtifactStore"/>.
/// </summary>
public sealed record PlatformCacheTargetSpec(
    string TargetKey,
    Guid? ProfileGuid,
    string DisplayName,
    string PipelineId,
    BuildTarget TargetPlatform,
    TexturePlatformSettings TextureSettings,
    bool CompressMeshVertexData,
    string EffectiveSettingsHash,
    string? AndroidApprovedTracePath = null,
    bool UseIosSimulator = false)
{
    public static PlatformCacheTargetSpec FromProfile(
        BuildProfileHandle handle,
        BuildSettings shared)
    {
        ArgumentNullException.ThrowIfNull(shared);
        BuildProfile profile = handle.Profile;
        string pipelineId = string.IsNullOrWhiteSpace(profile.PipelineId) ? "xengine.desktop" : profile.PipelineId;
        BuildTarget target = ResolveBuildTarget(pipelineId, profile.PlatformSettings);
        TexturePlatformSettings textureSettings = ResolveTextureSettings(profile, target);
        bool compressMesh = profile.AssetImportOverrides is { Enabled: true, CompressMeshVertexData: true };
        string? androidTrace = profile.PlatformSettings is AndroidBuildProfile abp
            ? abp.ApprovedShaderVariantTracePath
            : null;
        bool useIosSim = profile.PlatformSettings is IosBuildProfile ibp && ibp.UseSimulator;

        string settingsHash = ComputeEffectiveSettingsHash(target, textureSettings, compressMesh);
        string targetKey = BuildTargetKey(target, handle.Guid, settingsHash);

        return new PlatformCacheTargetSpec(
            TargetKey: targetKey,
            ProfileGuid: handle.Guid,
            DisplayName: handle.DisplayName,
            PipelineId: pipelineId,
            TargetPlatform: target,
            TextureSettings: textureSettings,
            CompressMeshVertexData: compressMesh,
            EffectiveSettingsHash: settingsHash,
            AndroidApprovedTracePath: androidTrace,
            UseIosSimulator: useIosSim);
    }

    public static PlatformCacheTargetSpec FromPipeline(
        string pipelineId,
        BuildSettings shared,
        BuildProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(shared);
        string normalized = string.IsNullOrWhiteSpace(pipelineId) ? "xengine.desktop" : pipelineId;
        PlatformBuildProfile? platformProfile = profile?.PlatformSettings;
        BuildTarget target = ResolveBuildTarget(normalized, platformProfile);
        TexturePlatformSettings textureSettings = ResolveTextureSettings(profile, target);
        bool compressMesh = profile?.AssetImportOverrides is { Enabled: true, CompressMeshVertexData: true };
        string? androidTrace = platformProfile is AndroidBuildProfile abp
            ? abp.ApprovedShaderVariantTracePath
            : null;
        bool useIosSim = platformProfile is IosBuildProfile ibp && ibp.UseSimulator;

        string settingsHash = ComputeEffectiveSettingsHash(target, textureSettings, compressMesh);
        string targetKey = BuildTargetKey(target, profile?.AssetID, settingsHash);
        string displayName = profile?.DisplayName ?? BuildProfileRegistry.ResolvePipelineDisplayName(normalized);

        return new PlatformCacheTargetSpec(
            TargetKey: targetKey,
            ProfileGuid: profile?.AssetID is { } g && g != Guid.Empty ? g : null,
            DisplayName: displayName,
            PipelineId: normalized,
            TargetPlatform: target,
            TextureSettings: textureSettings,
            CompressMeshVertexData: compressMesh,
            EffectiveSettingsHash: settingsHash,
            AndroidApprovedTracePath: androidTrace,
            UseIosSimulator: useIosSim);
    }

    public static PlatformCacheTargetSpec FromTarget(BuildTarget target, BuildSettings shared)
    {
        string pipelineId = PipelineIdForTarget(target);
        var textureSettings = new TexturePlatformSettings
        {
            Platform = target,
            Override = true,
            MaxTextureSize = 0,
            Format = TextureVariantFormat.Automatic,
            CompressionQuality = 50,
            ResizeAlgorithm = TextureResizeAlgorithm.Mitchell,
        };
        string settingsHash = ComputeEffectiveSettingsHash(target, textureSettings, compressMesh: false);
        string targetKey = BuildTargetKey(target, profileGuid: null, settingsHash);

        return new PlatformCacheTargetSpec(
            TargetKey: targetKey,
            ProfileGuid: null,
            DisplayName: target.ToString(),
            PipelineId: pipelineId,
            TargetPlatform: target,
            TextureSettings: textureSettings,
            CompressMeshVertexData: false,
            EffectiveSettingsHash: settingsHash);
    }

    public static BuildTarget ResolveBuildTarget(string pipelineId, PlatformBuildProfile? platformSettings)
    {
        if (string.Equals(pipelineId, "xengine.android", StringComparison.OrdinalIgnoreCase))
            return BuildTarget.Android;
        if (string.Equals(pipelineId, "xengine.ios", StringComparison.OrdinalIgnoreCase))
            return BuildTarget.iOS;
        if (string.Equals(pipelineId, "xengine.harmonyos", StringComparison.OrdinalIgnoreCase))
            return BuildTarget.HarmonyOS;
        if (string.Equals(pipelineId, "xengine.web", StringComparison.OrdinalIgnoreCase))
            return BuildTarget.Web;
        if (platformSettings is DesktopBuildProfile desktop)
            return desktop.Platform;

        return OperatingSystem.IsMacOS() ? BuildTarget.MacOS
            : OperatingSystem.IsLinux() ? BuildTarget.Linux
            : BuildTarget.Windows;
    }

    public static string PipelineIdForTarget(BuildTarget target) => target switch
    {
        BuildTarget.Android => "xengine.android",
        BuildTarget.iOS => "xengine.ios",
        BuildTarget.HarmonyOS => "xengine.harmonyos",
        BuildTarget.Web => "xengine.web",
        _ => "xengine.desktop",
    };

    private static TexturePlatformSettings ResolveTextureSettings(BuildProfile? profile, BuildTarget target)
    {
        TexturePlatformSettings baseline;
        if (target == BuildTarget.Android && profile?.PlatformSettings is AndroidBuildProfile android)
        {
            baseline = new TexturePlatformSettings
            {
                Platform = BuildTarget.Android,
                Override = true,
                MaxTextureSize = android.TextureMaxSize,
                Format = android.TextureFormat,
                CompressionQuality = android.TextureCompressionQuality,
                ResizeAlgorithm = TextureResizeAlgorithm.Mitchell,
            };
        }
        else
        {
            baseline = new TexturePlatformSettings
            {
                Platform = target,
                Override = true,
                MaxTextureSize = 0,
                Format = TextureVariantFormat.Automatic,
                CompressionQuality = 50,
                ResizeAlgorithm = TextureResizeAlgorithm.Mitchell,
            };
        }

        return profile?.AssetImportOverrides?.ApplyTo(baseline) ?? baseline;
    }

    public static string ComputeEffectiveSettingsHash(
        BuildTarget target,
        TexturePlatformSettings textureSettings,
        bool compressMesh)
    {
        var sb = new StringBuilder(128);
        sb.Append("v1|target=").Append((int)target)
            .Append("|texOverride=").Append(textureSettings.Override ? '1' : '0')
            .Append("|texMax=").Append(textureSettings.MaxTextureSize)
            .Append("|texFmt=").Append((int)textureSettings.Format)
            .Append("|texQ=").Append(textureSettings.CompressionQuality)
            .Append("|texResize=").Append((int)textureSettings.ResizeAlgorithm)
            .Append("|meshCompress=").Append(compressMesh ? '1' : '0');
        return PlatformVariantKey.ComputeStringSha256(sb.ToString());
    }

    private static string BuildTargetKey(BuildTarget target, Guid? profileGuid, string settingsHash)
    {
        string prefix = target.ToString().ToLowerInvariant();
        string shortHash = settingsHash.Length >= 12 ? settingsHash[..12].ToLowerInvariant() : settingsHash.ToLowerInvariant();
        if (profileGuid is { } g && g != Guid.Empty)
            return $"{prefix}-{g:N}-{shortHash}";
        return $"{prefix}-{shortHash}";
    }

    public static string SanitizeFileToken(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "default";
        var sb = new StringBuilder(key.Length);
        foreach (char ch in key)
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')
                sb.Append(ch);
            else
                sb.Append('_');
        }
        return sb.ToString();
    }
}
