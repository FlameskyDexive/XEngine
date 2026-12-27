// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Build;

namespace XEngine.Editor.Build.Web;

/// <summary>Controls how engine subsystem feature stripping is evaluated for Web / MiniGame builds.</summary>
public enum WebFeatureStripMode
{
    /// <summary>Inspect collected scenes, assets, and user assemblies to strip unused subsystems automatically.</summary>
    Auto = 0,
    /// <summary>Apply the explicit <see cref="WebFeatureStripOptions"/> toggles verbatim.</summary>
    Manual = 1,
    /// <summary>Disable feature stripping and retain all engine subsystems (platform caps like WebGPU still apply).</summary>
    Disabled = 2,
}

/// <summary>Declarative engine subsystem feature toggles for Web / MiniGame package size reduction.</summary>
public sealed class WebFeatureStripOptions
{
    public WebFeatureStripMode Mode = WebFeatureStripMode.Auto;
    public bool Enable3D = true;
    public bool Enable2D = true;
    public bool EnablePhysics3D = true;
    public bool EnablePhysics2D = true;
    public bool EnableNavigation = true;
    public bool EnableAudio = true;
    public bool EnablePostProcessing = true;
    public bool EnableTerrain = true;
    public bool EnableVideo = true;
    public bool EnableTimeline = true;
    public bool EnableWebGpu = true;

    public void ToDefault()
    {
        Mode = WebFeatureStripMode.Auto;
        Enable3D = true;
        Enable2D = true;
        EnablePhysics3D = true;
        EnablePhysics2D = true;
        EnableNavigation = true;
        EnableAudio = true;
        EnablePostProcessing = true;
        EnableTerrain = true;
        EnableVideo = true;
        EnableTimeline = true;
        EnableWebGpu = true;
    }
}

/// <summary>Resolved engine feature manifest produced for a single Web / MiniGame build.</summary>
internal sealed record WebResolvedFeatureManifest(
    WebFeatureStripMode Mode,
    string Source,
    bool Enable3D = true,
    bool Enable2D = true,
    bool EnablePhysics3D = true,
    bool EnablePhysics2D = true,
    bool EnableNavigation = true,
    bool EnableAudio = true,
    bool EnablePostProcessing = true,
    bool EnableTerrain = true,
    bool EnableVideo = true,
    bool EnableTimeline = true,
    bool EnableWebGpu = true)
{
    internal static WebResolvedFeatureManifest AllEnabled(bool allowWebGpu = true, WebFeatureStripMode mode = WebFeatureStripMode.Disabled, string source = "disabled") =>
        new(
            Mode: mode,
            Source: source,
            Enable3D: true,
            Enable2D: true,
            EnablePhysics3D: true,
            EnablePhysics2D: true,
            EnableNavigation: true,
            EnableAudio: true,
            EnablePostProcessing: true,
            EnableTerrain: true,
            EnableVideo: true,
            EnableTimeline: true,
            EnableWebGpu: allowWebGpu);

    internal static WebResolvedFeatureManifest FromManual(WebFeatureStripOptions options, bool platformAllowsWebGpu)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new WebResolvedFeatureManifest(
            Mode: WebFeatureStripMode.Manual,
            Source: "manual",
            Enable3D: options.Enable3D,
            Enable2D: options.Enable2D,
            EnablePhysics3D: options.EnablePhysics3D,
            EnablePhysics2D: options.EnablePhysics2D,
            EnableNavigation: options.EnableNavigation,
            EnableAudio: options.EnableAudio,
            EnablePostProcessing: options.EnablePostProcessing,
            EnableTerrain: options.EnableTerrain,
            EnableVideo: options.EnableVideo,
            EnableTimeline: options.EnableTimeline,
            EnableWebGpu: options.EnableWebGpu && platformAllowsWebGpu);
    }

    internal IReadOnlyList<(string SwitchName, string FeatureName, bool Enabled)> AllSwitches() =>
    [
        (RuntimeFeatureSwitches.Enable3DSwitch, "3D", Enable3D),
        (RuntimeFeatureSwitches.Enable2DSwitch, "2D", Enable2D),
        (RuntimeFeatureSwitches.EnablePhysics3DSwitch, "Physics3D", EnablePhysics3D),
        (RuntimeFeatureSwitches.EnablePhysics2DSwitch, "Physics2D", EnablePhysics2D),
        (RuntimeFeatureSwitches.EnableNavigationSwitch, "Navigation", EnableNavigation),
        (RuntimeFeatureSwitches.EnableAudioSwitch, "Audio", EnableAudio),
        (RuntimeFeatureSwitches.EnablePostProcessingSwitch, "PostProcessing", EnablePostProcessing),
        (RuntimeFeatureSwitches.EnableTerrainSwitch, "Terrain", EnableTerrain),
        (RuntimeFeatureSwitches.EnableVideoSwitch, "Video", EnableVideo),
        (RuntimeFeatureSwitches.EnableTimelineSwitch, "Timeline", EnableTimeline),
        (RuntimeFeatureSwitches.EnableWebGpuSwitch, "WebGpu", EnableWebGpu),
    ];

    internal IReadOnlyList<string> GetDisabledSwitchNames()
    {
        var switches = AllSwitches();
        var disabled = new List<string>();
        for (int i = 0; i < switches.Count; i++)
        {
            if (!switches[i].Enabled)
                disabled.Add(switches[i].SwitchName);
        }
        return disabled;
    }

    internal IReadOnlyList<string> GetDisabledFeatureNames()
    {
        var switches = AllSwitches();
        var disabled = new List<string>();
        for (int i = 0; i < switches.Count; i++)
        {
            if (!switches[i].Enabled)
                disabled.Add(switches[i].FeatureName);
        }
        return disabled;
    }

    internal object ToReportObject()
    {
        var switches = AllSwitches();
        var enabled = new List<string>();
        var stripped = new List<string>();
        for (int i = 0; i < switches.Count; i++)
        {
            if (switches[i].Enabled)
                enabled.Add(switches[i].FeatureName);
            else
                stripped.Add(switches[i].FeatureName);
        }
        return new
        {
            mode = Mode.ToString(),
            source = Source,
            enabledFeatures = enabled,
            strippedFeatures = stripped,
            strippedCount = stripped.Count,
        };
    }
}
