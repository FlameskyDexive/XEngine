// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Project-wide GAS configuration asset persisted as Echo text.
/// Holds default authoring directories, optional C# codegen paths, and Timeline defaults.
/// </summary>
[CreateAssetMenu("GAS/Settings")]
public sealed class GasSettingsAsset : ScriptableObject
{
    [TitleGroup("Authoring Paths", "Relative to the project Assets directory")]
    [FolderPath(ParentFolder = "Assets")]
    public string ConfigRootPath = "Assets/GAS";

    [TitleGroup("Authoring Paths")]
    [LabelText("Default Timeline FPS")]
    [Range(15f, 120f)]
    public int DefaultTimelineFrameRate = 30;

    [TitleGroup("Optional Code Generation", "Codegen is optional; GAS runs with pure C# or Echo assets without it")]
    [FolderPath(ParentFolder = "Assets")]
    public string GeneratedScriptsPath = "Assets/Scripts/GAS/Generated";

    [TitleGroup("Optional Code Generation")]
    public string GeneratedNamespace = "Game.GAS";

    [TitleGroup("Diagnostics")]
    [Range(64f, 4096f)]
    public int DebugLogCapacity = 512;

    public override void OnValidate()
    {
        if (DefaultTimelineFrameRate < 15) DefaultTimelineFrameRate = 15;
        if (DefaultTimelineFrameRate > 120) DefaultTimelineFrameRate = 120;
        if (DebugLogCapacity < 64) DebugLogCapacity = 64;
        if (string.IsNullOrWhiteSpace(ConfigRootPath)) ConfigRootPath = "Assets/GAS";
        if (string.IsNullOrWhiteSpace(GeneratedScriptsPath)) GeneratedScriptsPath = "Assets/Scripts/GAS/Generated";
        if (string.IsNullOrWhiteSpace(GeneratedNamespace)) GeneratedNamespace = "Game.GAS";
    }
}
