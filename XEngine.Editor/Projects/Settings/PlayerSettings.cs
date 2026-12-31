// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

using XEngine.Editor.GUI;

namespace XEngine.Editor.Projects.Settings;

/// <summary>
/// Player-facing defaults (Unity Player Settings → Resolution and Presentation). The default
/// orientation is applied by <see cref="PlayerSettingsLoader"/> at player startup; games can
/// still override it at runtime through <see cref="Screen.Orientation"/>.
/// </summary>
[ProjectSettings("Player", EditorIcons.Mobile, order: 15)]
public sealed class PlayerSettings : ProjectSettingsBase
{
    /// <summary>Orientation the player window requests at startup.</summary>
    public ScreenOrientation DefaultOrientation = ScreenOrientation.AutoRotation;
    /// <summary>Keep the display awake while the player is running (maps to <see cref="SleepTimeout.NeverSleep"/>).</summary>
    public bool KeepScreenOn = true;
    /// <summary>Keep running gameplay when the desktop player window loses focus.</summary>
    public bool RunInBackground = true;
    /// <summary>Target player frame rate across desktop and mobile hosts (0 = platform default / unlimited).</summary>
    public int TargetFrameRate;

    public bool AutoRotateToPortrait = true;
    public bool AutoRotateToPortraitUpsideDown = true;
    public bool AutoRotateToLandscapeLeft = true;
    public bool AutoRotateToLandscapeRight = true;

    public override void Apply()
    {
        // Orientation only means something to a play-mode/player window; the editor window is
        // desktop-controlled and must keep its own state.
        if (Runtime.Application.IsEditor && !Runtime.Application.IsPlaying)
            return;

        Screen.AutoRotateToPortrait = AutoRotateToPortrait;
        Screen.AutoRotateToPortraitUpsideDown = AutoRotateToPortraitUpsideDown;
        Screen.AutoRotateToLandscapeLeft = AutoRotateToLandscapeLeft;
        Screen.AutoRotateToLandscapeRight = AutoRotateToLandscapeRight;
        Screen.Orientation = DefaultOrientation;
        Screen.SleepTimeout = KeepScreenOn ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        Runtime.Application.RunInBackground = RunInBackground;
        if (!Runtime.Application.IsEditor)
            Runtime.Application.TargetFrameRate = Math.Max(0, TargetFrameRate);
    }

    public override void ResetToDefaults()
    {
        TargetFrameRate = 0;
        KeepScreenOn = true;
        RunInBackground = true;
        DefaultOrientation = ScreenOrientation.AutoRotation;
        AutoRotateToPortrait = true;
        AutoRotateToPortraitUpsideDown = true;
        AutoRotateToLandscapeLeft = true;
        AutoRotateToLandscapeRight = true;
    }

    public override void OnGUI(Paper paper, float width)
    {
        EditorGUI.SettingsIntSlider(paper, "player_frame_limit", XEngine.Rosetta.Loc.Get("settings.player.fps_limit"), TargetFrameRate, 0, 240,
            value => { TargetFrameRate = value; EditorRegistries.SaveSettings(); });
        EditorGUI.SettingsToggle(paper, "player_keep_awake", XEngine.Rosetta.Loc.Get("settings.player.keep_screen_awake"), KeepScreenOn,
            value => { KeepScreenOn = value; Apply(); EditorRegistries.SaveSettings(); });
        EditorGUI.SettingsToggle(paper, "player_run_in_bg", "Run In Background", RunInBackground,
            value => { RunInBackground = value; Apply(); EditorRegistries.SaveSettings(); });
        Origami.Header(paper, "player_h_orientation", $"{EditorIcons.Mobile}  {XEngine.Rosetta.Loc.Get("settings.player.resolution")}").Underline().Show();

        EditorGUI.SettingsEnumDropdown(paper, "player_default_orientation", XEngine.Rosetta.Loc.Get("settings.player.default_orientation"), DefaultOrientation,
            value => { DefaultOrientation = value; Apply(); EditorRegistries.SaveSettings(); });

        if (DefaultOrientation != ScreenOrientation.AutoRotation)
            return;

        paper.Box("player_sp_autorotate").Height(8);
        Origami.Header(paper, "player_h_autorotate", $"{EditorIcons.ArrowsRotate}  {XEngine.Rosetta.Loc.Get("settings.player.allowed_orientations")}").Underline().Show();

        EditorGUI.SettingsToggle(paper, "player_auto_portrait", XEngine.Rosetta.Loc.Get("settings.player.portrait"), AutoRotateToPortrait,
            value => { AutoRotateToPortrait = value; Apply(); EditorRegistries.SaveSettings(); });
        EditorGUI.SettingsToggle(paper, "player_auto_portrait_down", XEngine.Rosetta.Loc.Get("settings.player.portrait_upside_down"), AutoRotateToPortraitUpsideDown,
            value => { AutoRotateToPortraitUpsideDown = value; Apply(); EditorRegistries.SaveSettings(); });
        EditorGUI.SettingsToggle(paper, "player_auto_landscape_left", XEngine.Rosetta.Loc.Get("settings.player.landscape_left"), AutoRotateToLandscapeLeft,
            value => { AutoRotateToLandscapeLeft = value; Apply(); EditorRegistries.SaveSettings(); });
        EditorGUI.SettingsToggle(paper, "player_auto_landscape_right", XEngine.Rosetta.Loc.Get("settings.player.landscape_right"), AutoRotateToLandscapeRight,
            value => { AutoRotateToLandscapeRight = value; Apply(); EditorRegistries.SaveSettings(); });
    }
}
