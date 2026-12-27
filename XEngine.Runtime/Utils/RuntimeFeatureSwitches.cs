// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics.CodeAnalysis;

namespace XEngine.Runtime.Build;

/// <summary>
/// Declarative ILLink feature switches controlled at build time via
/// <c>&lt;RuntimeHostConfigurationOption Include="XEngine.Features.*" Value="false" Trim="true" /&gt;</c>.
/// All switches default to <see langword="true"/> when unset so Editor and desktop builds preserve
/// every subsystem without extra configuration.
/// </summary>
public static class RuntimeFeatureSwitches
{
    public const string Enable3DSwitch = "XEngine.Features.Enable3D";
    public const string Enable2DSwitch = "XEngine.Features.Enable2D";
    public const string EnablePhysics3DSwitch = "XEngine.Features.EnablePhysics3D";
    public const string EnablePhysics2DSwitch = "XEngine.Features.EnablePhysics2D";
    public const string EnableNavigationSwitch = "XEngine.Features.EnableNavigation";
    public const string EnableAudioSwitch = "XEngine.Features.EnableAudio";
    public const string EnablePostProcessingSwitch = "XEngine.Features.EnablePostProcessing";
    public const string EnableTerrainSwitch = "XEngine.Features.EnableTerrain";
    public const string EnableVideoSwitch = "XEngine.Features.EnableVideo";
    public const string EnableTimelineSwitch = "XEngine.Features.EnableTimeline";
    public const string EnableWebGpuSwitch = "XEngine.Features.EnableWebGpu";

    [FeatureSwitchDefinition(Enable3DSwitch)]
    public static bool Is3DEnabled =>
        !AppContext.TryGetSwitch(Enable3DSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(Enable2DSwitch)]
    public static bool Is2DEnabled =>
        !AppContext.TryGetSwitch(Enable2DSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnablePhysics3DSwitch)]
    public static bool IsPhysics3DEnabled =>
        !AppContext.TryGetSwitch(EnablePhysics3DSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnablePhysics2DSwitch)]
    public static bool IsPhysics2DEnabled =>
        !AppContext.TryGetSwitch(EnablePhysics2DSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnableNavigationSwitch)]
    public static bool IsNavigationEnabled =>
        !AppContext.TryGetSwitch(EnableNavigationSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnableAudioSwitch)]
    public static bool IsAudioEnabled =>
        !AppContext.TryGetSwitch(EnableAudioSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnablePostProcessingSwitch)]
    public static bool IsPostProcessingEnabled =>
        !AppContext.TryGetSwitch(EnablePostProcessingSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnableTerrainSwitch)]
    public static bool IsTerrainEnabled =>
        !AppContext.TryGetSwitch(EnableTerrainSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnableVideoSwitch)]
    public static bool IsVideoEnabled =>
        !AppContext.TryGetSwitch(EnableVideoSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnableTimelineSwitch)]
    public static bool IsTimelineEnabled =>
        !AppContext.TryGetSwitch(EnableTimelineSwitch, out bool enabled) || enabled;

    [FeatureSwitchDefinition(EnableWebGpuSwitch)]
    public static bool IsWebGpuEnabled =>
        !AppContext.TryGetSwitch(EnableWebGpuSwitch, out bool enabled) || enabled;
}
