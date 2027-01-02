using System;
using System.Collections.Generic;

using XEngine.Editor.GUI;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Whether the Game view shows the raw game image or frames it in a simulated device.</summary>
internal enum GameViewMode
{
    Game,
    Simulator,
}

/// <summary>What happens to the editor layout when play mode starts.</summary>
internal enum PlayFocusMode
{
    /// <summary>Focus the Game view tab (Unity's default).</summary>
    Focused,
    /// <summary>Leave the current tab alone, so the Scene view stays visible while playing.</summary>
    Unfocused,
    /// <summary>Focus AND maximize the Game view for the duration of play mode (Unity's Maximize on Play).</summary>
    Maximized,
}

/// <summary>
/// The Game view toolbar: view mode, target display, resolution or simulated device, zoom, play-focus
/// behaviour, mute, stats and gizmos. Kept in its own file so <see cref="GameViewPanel"/> stays about
/// rendering and input routing.
/// </summary>
public partial class GameViewPanel
{
    private const int PlayFocusStateVersion = 1;
    private const string StatsShortcutId = "Game View/Toggle Stats";
    private static readonly List<WeakReference<GameViewPanel>> s_openGameViews = new();
    private PlayFocusMode _playFocus;
    private bool _lowResolutionForAspectRatios;

    /// <summary>Each Game view owns its own focus-on-play preference, as in Unity's Game window.</summary>
    internal PlayFocusMode PlayFocus
    {
        get => _playFocus;
        set => SetPlayFocus(value);
    }

    public GameViewPanel()
    {
        // Unity's GameViewShortcut for Stats has no default key; users can bind it in Shortcuts.
        ShortcutManager.Register(StatsShortcutId, "Toggle Stats", KeyCode.Unknown);
        PruneOpenGameViews();
        _playFocus = s_openGameViews.Count == 0 ? PlayFocusMode.Focused : PlayFocusMode.Unfocused;
        s_openGameViews.Add(new WeakReference<GameViewPanel>(this));
    }

    private void SetPlayFocus(PlayFocusMode value)
    {
        if (_playFocus == value) return;
        if (value == PlayFocusMode.Maximized)
        {
            PruneOpenGameViews();
            for (int i = 0; i < s_openGameViews.Count; i++)
            {
                if (!s_openGameViews[i].TryGetTarget(out GameViewPanel? other)
                    || ReferenceEquals(other, this) || other._playFocus != PlayFocusMode.Maximized)
                    continue;
                // A later Maximized choice owns the single maximize-on-play slot.
                other._playFocus = PlayFocusMode.Unfocused;
            }
        }
        _playFocus = value;
    }

    private static void PruneOpenGameViews()
    {
        for (int i = s_openGameViews.Count - 1; i >= 0; i--)
            if (!s_openGameViews[i].TryGetTarget(out _)) s_openGameViews.RemoveAt(i);
    }

    private static int RegistrationIndex(GameViewPanel panel)
    {
        PruneOpenGameViews();
        for (int i = 0; i < s_openGameViews.Count; i++)
            if (s_openGameViews[i].TryGetTarget(out GameViewPanel? view) && ReferenceEquals(view, panel))
                return i;
        return -1;
    }

    private void UnregisterOpenGameView()
    {
        for (int i = s_openGameViews.Count - 1; i >= 0; i--)
            if (!s_openGameViews[i].TryGetTarget(out GameViewPanel? view) || ReferenceEquals(view, this))
                s_openGameViews.RemoveAt(i);
    }

    /// <summary>Unity allows several Game views side by side; the primary menu entry keeps
    /// focus-if-open semantics, this one always spawns another instance.</summary>
    [MenuItem("Window/General/New Game View", priority: 2)]
    static void OpenNewGameView() => EditorApplication.Instance?.OpenPanelInstance(new GameViewPanel());

    private static float ControlHeight => EditorTheme.GameViewChrome.ControlHeight;
    private static OrigamiGameViewStyle Chrome => EditorTheme.GameViewChrome;
    private const float UnityScaleSliderMaxWidth = 150f;
    private const float UnityScaleSliderSnapThreshold = 4f;
    private const float FrameDebuggerStatusWidth = 112f;
    private const float FrameDebuggerLabelGap = 4f;
    private void DrawToolbar(Paper paper, Scribe.FontFile font, float width, float height)
    {
        HandleStatsShortcut();
        bool simulator = _viewMode == GameViewMode.Simulator;
        bool frameDebuggerEnabled = XEngine.Runtime.Rendering.FrameDebugger.IsEnabled;
        float frameDebuggerStatusWidth = frameDebuggerEnabled ? FrameDebuggerStatusWidth : 0f;
        // Toolbar children use stretch margins for vertical centering; those suppress RowBetween,
        // so the enabled state reserves explicit leading margins on the action controls.
        float frameDebuggerActionGapWidth = frameDebuggerEnabled ? FrameDebuggerLabelGap * 5f : 0f;
        float frameDebuggerGroupGapWidth = frameDebuggerEnabled ? FrameDebuggerLabelGap : 0f;
        // Unity 7's installed GameView.DoToolbarGUI has no width-dependent overflow branch. Its
        // behavior when this fixed toolbar is narrower than its controls was not observable, so
        // this is an XEngine-only accessibility adaptation: preserve every action in a compact menu.
        float fixedWidth = (simulator ? 771f : 693f) + frameDebuggerStatusWidth
            + frameDebuggerActionGapWidth + frameDebuggerGroupGapWidth;
        bool compact = width < fixedWidth + 30f;
        float modeWidth = compact ? 54f : 90f;
        float displayWidth = compact ? 42f : 80f;
        float targetWidth = compact ? 100f : simulator ? 190f : 160f;
        float chromeWidth = compact ? modeWidth + displayWidth + targetWidth
            : simulator ? 408f : 330f;

        using (paper.Row("gv_tb").Width(width).Height(height).RowBetween(0)
            .BackgroundColor(Chrome.ToolbarBackground).Clip().Enter())
        {
            using (paper.Row("gv_tb_chrome").Width(chromeWidth).Height(ControlHeight).RowBetween(0).Enter())
            {
                AttachPaintRegion(paper);
                string modeLabel = Loc.Get(simulator ? "game.simulator" : "panel.game");
                Menu(paper, font, "gv_tb_mode", modeLabel,
                    modeWidth, Loc.Get("game.view_mode_tooltip"), menu =>
                {
                    menu.Header(Loc.Get("game.view_mode"));
                    menu.Item(Loc.Get("panel.game"), () => SetViewMode(GameViewMode.Game),
                        on: !simulator, icon: EditorIcons.Gamepad);
                    menu.Item(Loc.Get("game.simulator"), () => SetViewMode(GameViewMode.Simulator),
                        on: simulator, icon: EditorIcons.MobileScreen);
                });

                Menu(paper, font, "gv_tb_display",
                    compact ? CompactDisplayLabels[_displayIndex] : DisplayName(_displayIndex), displayWidth,
                    Loc.Get("game.display_tooltip"), menu =>
                {
                    menu.Header(Loc.Get("game.display"));
                    for (int i = 0; i < MaxDisplays; i++)
                    {
                        int index = i;
                        menu.Item(DisplayName(index), () =>
                        {
                            _displayIndex = index;
                            _renderSchedule.Invalidate();
                        }, on: index == _displayIndex);
                    }
                });

            if (simulator)
            {
                Menu(paper, font, "gv_tb_device", GameViewDevices.All[_deviceIndex].Name,
                    targetWidth, Loc.Get("game.device_tooltip"), menu =>
                    {
                        menu.Header(Loc.Get("game.device"));
                        for (int i = 0; i < GameViewDevices.All.Length; i++)
                        {
                            int index = i;
                            menu.Item(GameViewDevices.All[index].Name, () =>
                            {
                                _deviceIndex = index;
                                InvalidateRT();
                            }, on: index == _deviceIndex);
                        }
                    });

                if (!compact)
                {
                    IconToggle(paper, font, "gv_tb_rotate", EditorIcons.RotateRight_I, _landscape,
                        Loc.Get("game.rotate_tooltip"), CycleSimulatorOrientation);
                    IconToggle(paper, font, "gv_tb_safe", EditorIcons.BorderAll_I, _showSafeArea,
                        Loc.Get("game.safe_area_tooltip"), () => _showSafeArea = !_showSafeArea);
                }
            }
            else
            {
                Menu(paper, font, "gv_tb_res", CurrentResolution.name,
                    targetWidth, Loc.Get("game.resolution_tooltip"), menu => BuildResolutionMenu(menu, paper.DpiScale));
            }

            }

            // Scale: the slider is a multiplier on top of "fit to panel", and the readout shows the
            // resulting pixel scale — so a 1920x1080 target in a small panel reads e.g. "0.45x".
            paper.Box("gv_tb_scale_l").Width(compact ? 30f : 34f).Height(ControlHeight)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                .Text(Loc.Get("game.scale"), font).TextColor(EditorTheme.Ink300)
                .FontSize(12f).Alignment(TextAlignment.MiddleLeft);

            // Keep Unity's installed 30..150 slider range. The narrow XEngine adaptation moves
            // only secondary actions to More; the scene target, scale slider and readout stay visible.
            float sliderWidth = compact ? 30f : Math.Clamp(width - fixedWidth, 30f, 150f);
            float scaleMinimum = MathF.Max(0.01f, _minimumScale);
            float scaleMaximum = MathF.Max(scaleMinimum, _maximumScale);
            float scaleValue = Math.Clamp(_zoom > 0f ? _zoom : _defaultScale, scaleMinimum, scaleMaximum);
            using (paper.Box("gv_tb_scale_c").Width(sliderWidth).Height(ControlHeight)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                .Tooltip(Loc.Get("game.scale_tooltip")).Enter())
                Origami.Slider(paper, "gv_tb_scale", MathF.Log10(scaleValue), value =>
                {
                    SetScaleFromSlider(SnapScaleSlider(MathF.Pow(10f, value), scaleMinimum, scaleMaximum));
                }, MathF.Log10(scaleMinimum), MathF.Log10(scaleMaximum))
                .Small().Width(UnitValue.Stretch()).ShowValue(false).Show();

            paper.Box("gv_tb_scale_v").Width(40).Height(ControlHeight)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                .Text(_effectiveScale.ToString("G2", System.Globalization.CultureInfo.InvariantCulture) + "x", font).TextColor(EditorTheme.Ink400)
                .FontSize(12f).Alignment(TextAlignment.MiddleRight);

            paper.Box("gv_tb_space").Width(UnitValue.Stretch())
                .MinWidth(frameDebuggerEnabled ? FrameDebuggerLabelGap : 0f)
                .Height(ControlHeight).IsNotInteractable();

            if (compact)
            {
                paper.Box("gv_tb_more").Width(24).Height(ControlHeight)
                    .Hovered.BackgroundColor(Chrome.ToolbarHover).End()
                    .Icon(paper, EditorIcons.EllipsisVertical_I, EditorTheme.Ink300, size: 14f)
                    .Tooltip("XEngine compact layout: More Game View controls")
                    .OnClick(this, (panel, _) => ((GameViewPanel)panel).OpenCompactToolbarMenu());
            }
            else
            {
                using (paper.Row("gv_tb_actions")
                    .Width(224f + frameDebuggerStatusWidth + frameDebuggerActionGapWidth)
                    .Height(ControlHeight).RowBetween(0).Enter())
                {
                    if (frameDebuggerEnabled)
                    {
                        paper.Box("gv_tb_frame_debugger_status").Width(FrameDebuggerStatusWidth).Height(ControlHeight)
                            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                            .Text("Frame Debugger On", font).TextColor(EditorTheme.Ink400)
                            .FontSize(12f).Alignment(TextAlignment.MiddleLeft);
                    }

                    Menu(paper, font, "gv_tb_focus",
                        GetPlayFocusLabel(_playFocus),
                        110f, Loc.Get("game.play_focus_tooltip"), BuildPlayFocusMenu,
                        enabled: CanChangePlayFocus,
                        leftMargin: frameDebuggerEnabled ? FrameDebuggerLabelGap : 0f);

                    FrameDebuggerButton(paper,
                        frameDebuggerEnabled ? FrameDebuggerLabelGap : 0f);

                    IconToggle(paper, font, "gv_tb_mute",
                        GameViewToolbarIcons.Get(EditorAudio.GameViewMuted ? 1 : 0, paper.DpiScale),
                        EditorAudio.GameViewMuted, Loc.Get("game.mute_tooltip"), ToggleMute,
                        frameDebuggerEnabled ? FrameDebuggerLabelGap : 0f);

                    IconToggle(paper, font, "gv_tb_shortcuts",
                        GameViewShortcutIcons.Get(ShortcutIntegration.ignoreWhenPlayModeFocused, paper.DpiScale),
                        ShortcutIntegration.ignoreWhenPlayModeFocused, ShortcutIntegration.ToggleLabel,
                        ShortcutIntegration.ToggleIgnoreWhenPlayModeFocused,
                        frameDebuggerEnabled ? FrameDebuggerLabelGap : 0f);

                    TextToggle(paper, font, "gv_tb_stats", Loc.Get("game.stats"), 42f, _showStats,
                        GetStatsTooltip(), () => _showStats = !_showStats,
                        frameDebuggerEnabled ? FrameDebuggerLabelGap : 0f);
                }

                GizmoSplitButton(paper, font);
            }
        }
    }

    /// <summary>Matches Unity 7's GameView zoom-slider snap: snap to an integer zoom when it
    /// lands within four pixels of that tick on the installed 150px slider range.</summary>
    internal static float SnapScaleSlider(float scale, float minimum, float maximum)
    {
        if (!float.IsFinite(minimum) || minimum <= 0f) minimum = 0.01f;
        if (!float.IsFinite(maximum) || maximum < minimum) maximum = minimum;
        if (!float.IsFinite(scale)) return minimum;
        scale = Math.Clamp(scale, minimum, maximum);
        if (!(scale > minimum && scale < maximum)) return scale;

        float logMinimum = MathF.Log10(minimum);
        float logMaximum = MathF.Log10(maximum);
        float logRange = logMaximum - logMinimum;
        if (!float.IsFinite(logRange) || logRange <= 0f) return scale;

        float nearest = scale;
        float nearestDistance = UnityScaleSliderSnapThreshold;
        float lowerTick = MathF.Floor(scale);
        float upperTick = MathF.Ceiling(scale);
        ConsiderTick(lowerTick);
        if (upperTick != lowerTick) ConsiderTick(upperTick);
        return nearest;

        void ConsiderTick(float tick)
        {
            if (tick < 1f || tick < minimum || tick > maximum) return;
            float distance = UnityScaleSliderMaxWidth
                * MathF.Abs(MathF.Log10(scale) - MathF.Log10(tick)) / logRange;
            if (distance < nearestDistance)
            {
                nearest = tick;
                nearestDistance = distance;
            }
        }
    }

    private static bool CanChangePlayFocus => !XEngine.Runtime.Application.IsPlaying || XEngine.Runtime.Application.IsPaused;

    private void HandleStatsShortcut()
    {
        if (DockSpace.FocusedPanel == this && ShortcutManager.IsPressed(StatsShortcutId))
            _showStats = !_showStats;
    }

    internal static string GetStatsTooltip()
    {
        string tooltip = Loc.Get("game.stats_tooltip");
        ShortcutBinding? binding = ShortcutManager.GetBinding(StatsShortcutId);
        return binding == null || binding.Key == KeyCode.Unknown
            ? tooltip
            : $"{tooltip} ({ShortcutManager.GetDisplayString(binding)})";
    }

    internal static string GetPlayFocusLabel(PlayFocusMode mode) => mode switch
    {
        // Unity's EnterPlayModeBehavior enum member is PlayMaximized, displayed as "Play Maximized".
        PlayFocusMode.Maximized => "Play Maximized",
        PlayFocusMode.Unfocused => Loc.Get("game.play_unfocused"),
        _ => Loc.Get("game.play_focused"),
    };

    private void BuildPlayFocusMenu(ContextBuilder menu)
    {
        menu.Header(Loc.Get("game.play_focus"));
        menu.Item(Loc.Get("game.play_focused"), () => PlayFocus = PlayFocusMode.Focused,
            on: _playFocus == PlayFocusMode.Focused);
        menu.Item("Play Maximized", () => PlayFocus = PlayFocusMode.Maximized,
            on: _playFocus == PlayFocusMode.Maximized);
        menu.Item(Loc.Get("game.play_unfocused"), () => PlayFocus = PlayFocusMode.Unfocused,
            on: _playFocus == PlayFocusMode.Unfocused);
    }

    private void OpenCompactToolbarMenu()
        => Origami.ContextMenuAtPointer(BuildCompactToolbarMenu);

    private void BuildCompactToolbarMenu(ContextBuilder menu)
    {
        menu.Submenu(Loc.Get("game.play_focus"), BuildPlayFocusMenu, enabled: CanChangePlayFocus)
            .Separator()
            .Toggle("Frame Debugger", OpenFrameDebuggerAndToggle,
                () => XEngine.Runtime.Rendering.FrameDebugger.IsEnabled)
            .Toggle("Mute", ToggleMute, () => EditorAudio.GameViewMuted)
            .Toggle(ShortcutIntegration.ToggleLabel, ShortcutIntegration.ToggleIgnoreWhenPlayModeFocused,
                () => ShortcutIntegration.ignoreWhenPlayModeFocused)
            .Toggle(Loc.Get("game.stats"), () => _showStats = !_showStats, () => _showStats)
            .Toggle(Loc.Get("game.gizmos"), ToggleGizmos, () => _showGizmos)
            .Item(Loc.Get("scene.gizmos_menu_tooltip"), () => SceneView.GizmosWindow.Toggle(this));

        if (_viewMode == GameViewMode.Simulator)
        {
            menu.Separator()
                .Toggle(Loc.Get("game.rotate_tooltip"), CycleSimulatorOrientation, () => _landscape)
                .Toggle("Portrait", () => SetSimulatorOrientation(ScreenOrientation.Portrait),
                    () => ResolvedSimulatorOrientation == ScreenOrientation.Portrait)
                .Toggle("Landscape Left (Cutout Left)", () => SetSimulatorOrientation(ScreenOrientation.LandscapeLeft),
                    () => ResolvedSimulatorOrientation == ScreenOrientation.LandscapeLeft)
                .Toggle("Landscape Right (Cutout Right)", () => SetSimulatorOrientation(ScreenOrientation.LandscapeRight),
                    () => ResolvedSimulatorOrientation == ScreenOrientation.LandscapeRight)
                .Toggle("Portrait Upside Down", () => SetSimulatorOrientation(ScreenOrientation.PortraitUpsideDown),
                    () => ResolvedSimulatorOrientation == ScreenOrientation.PortraitUpsideDown)
                .Separator()
                .Toggle(Loc.Get("game.safe_area_tooltip"), () => _showSafeArea = !_showSafeArea,
                    () => _showSafeArea);
        }
    }

    private static void OpenFrameDebuggerAndToggle()
    {
        EditorApplication? editor = EditorApplication.Instance;
        editor?.OpenPanel(typeof(FrameDebuggerPanel));

        ToggleFrameDebuggerCapture();
    }

    internal static void ToggleFrameDebuggerCapture()
    {
        if (XEngine.Runtime.Rendering.FrameDebugger.IsEnabled)
            XEngine.Runtime.Rendering.FrameDebugger.Disable();
        else
            XEngine.Runtime.Rendering.FrameDebugger.Enable();

        EditorApplication.Instance?.InvalidateSurface(
            EditorSurfaceDirtyReason.GameView | EditorSurfaceDirtyReason.ExplicitRepaint);
    }

    private static void ToggleMute()
    {
        EditorAudio.GameViewMuted = !EditorAudio.GameViewMuted;
        EditorAudio.Apply();
    }

    internal GameViewMode ViewMode
    {
        get => _viewMode;
        set => SetViewMode(value);
    }

    private void SetViewMode(GameViewMode mode)
    {
        if (_viewMode == mode) return;
        _viewMode = mode;
        if (mode != GameViewMode.Simulator && _ownsSimulatedDisplay)
        {
            _ownsSimulatedDisplay = false;
            Screen.ClearSimulatedDisplay();
        }
        InvalidateRT();
    }

    private static readonly string[] CompactDisplayLabels = ["D1", "D2", "D3", "D4", "D5", "D6", "D7", "D8"];

    private static string DisplayName(int index) => Loc.Get("game.display_n", new { n = index + 1 });

    private void ToggleGizmos()
    {
        _showGizmos = !_showGizmos;
        _renderSchedule.Invalidate();
    }

    private bool LowResolutionForCurrentScaleMinimum(float backingScale)
    {
        if (_viewMode != GameViewMode.Game) return false;
        var (_, targetW, targetH) = CurrentResolution;
        return GameViewViewportNavigation.UsesLowResolutionAspectRatioMinimum(
            targetW, targetH, _lowResolutionForAspectRatios, backingScale);
    }

    private void SetLowResolutionAspectRatios(bool enabled, float backingScale)
    {
        bool forceLowResolution = GameViewViewportNavigation.ForceLowResolutionAspectRatios(backingScale);
        bool next = forceLowResolution || enabled;
        if (_lowResolutionForAspectRatios == next) return;
        _lowResolutionForAspectRatios = next;

        bool affectsCurrentSize = _viewMode == GameViewMode.Game
            && GameViewViewportNavigation.IsAspectRatioResolution(CurrentResolution.w, CurrentResolution.h);
        _wheelZoomSnap.Cancel();
        if (affectsCurrentSize)
        {
            // Unity snaps to the new minScale when this option changes on an aspect size.
            // Resetting to fit lets UpdateViewportScaleRange apply that same new minimum.
            _zoom = 0f;
            _viewPan = Float2.Zero;
            _scaleFollowsDefault = true;
            _scaleRangeInitialized = false;
            InvalidateRT();
        }
        else
        {
            _renderSchedule.Invalidate();
        }
    }

    private void BuildResolutionMenu(ContextBuilder menu, float backingScale)
    {
        menu.Header(Loc.Get("game.resolution"));
        bool forced = GameViewViewportNavigation.ForceLowResolutionAspectRatios(backingScale);
        menu.Toggle(Loc.Get("game.low_resolution_aspect_ratios"),
            () => SetLowResolutionAspectRatios(!_lowResolutionForAspectRatios, backingScale),
            () => forced || _lowResolutionForAspectRatios,
            enabled: !forced);
        menu.Separator();
        for (int i = 0; i < Resolutions.Length; i++)
        {
            int index = i;
            menu.Item(Resolutions[index].name, () =>
            {
                _resolutionIndex = index;
                _viewMode = GameViewMode.Game;
                InvalidateRT();
            }, on: index == _resolutionIndex);
        }

        if (_customResolutions.Count > 0)
        {
            menu.Separator();
            for (int i = 0; i < _customResolutions.Count; i++)
            {
                int index = Resolutions.Length + i;
                menu.Item(_customResolutions[i].name, () =>
                {
                    _resolutionIndex = index;
                    _viewMode = GameViewMode.Game;
                    InvalidateRT();
                }, on: index == _resolutionIndex);
            }
        }

        menu.Separator();
        menu.Item("Add Custom...", ShowAddCustomResolutionDialog, icon: EditorIcons.Plus);
        if (_customResolutions.Count > 0)
            menu.Submenu("Remove Custom", sub =>
            {
                for (int i = 0; i < _customResolutions.Count; i++)
                {
                    int custom = i;
                    sub.Item(_customResolutions[custom].name, () =>
                    {
                        _customResolutions.RemoveAt(custom);
                        if (_resolutionIndex >= Resolutions.Length + _customResolutions.Count)
                            _resolutionIndex = 0;
                        InvalidateRT();
                    });
                }
            }, icon: EditorIcons.Trash);
    }

    private int _customResW = 1920, _customResH = 1080;

    private void ShowAddCustomResolutionDialog()
    {
        Origami.Dialog("Add Custom Resolution", p =>
        {
            using (p.Row("gv_custom_res_row").Height(24).RowBetween(6).Enter())
            {
                p.Box("gv_custom_res_wl").Width(44).Height(24).IsNotInteractable()
                    .Text("Width", EditorTheme.DefaultFont).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                Origami.NumericField(p, "gv_custom_res_w", _customResW, v => _customResW = Math.Clamp(v, 16, 16384))
                    .Width(80).Height(24).Show();
                p.Box("gv_custom_res_hl").Width(48).Height(24).IsNotInteractable()
                    .Text("Height", EditorTheme.DefaultFont).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                Origami.NumericField(p, "gv_custom_res_h", _customResH, v => _customResH = Math.Clamp(v, 16, 16384))
                    .Width(80).Height(24).Show();
            }
        }, 340)
        .Button("Add", () =>
        {
            _customResolutions.Add(($"{_customResW}x{_customResH}", _customResW, _customResH));
            _resolutionIndex = Resolutions.Length + _customResolutions.Count - 1;
            _viewMode = GameViewMode.Game;
            InvalidateRT();
        }, OrigamiVariant.Primary)
        .Button("Cancel", () => { });
    }

    /// <summary>
    /// The Gizmos control, built exactly like the Scene view's: the left half is this view's own
    /// master switch, the caret opens the shared <see cref="SceneView.GizmosWindow"/>. Everything in
    /// that window is global, so a type hidden in one view is hidden in both — matching Unity.
    /// </summary>
    private void GizmoSplitButton(Paper paper, Scribe.FontFile font)
    {
        using (paper.Row("gv_tb_gizmos").Width(65).Height(ControlHeight)
            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .Enter())
        {
            paper.Box("gv_tb_gizmos_on").Width(46).Height(ControlHeight)
                .BackgroundColor(_showGizmos ? Chrome.ToolbarChecked : Color.Transparent)
                .Hovered.BackgroundColor(Chrome.ToolbarHover).End()
                .Text(Loc.Get("game.gizmos"), font)
                .TextColor(_showGizmos ? EditorTheme.Ink500 : EditorTheme.Ink400)
                .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get("game.gizmos_tooltip"))
                .OnClick(0, (_, _) => ToggleGizmos());

            paper.Box("gv_tb_gizmos_div").Width(1).Height(ControlHeight)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            var caret = paper.Box("gv_tb_gizmos_dd").Width(18).Height(ControlHeight)
                .Hovered.BackgroundColor(Chrome.ToolbarHover).End()
                .Icon(paper, GameViewToolbarIcons.Get(3, paper.DpiScale), EditorTheme.Ink300, size: 15f)
                .Tooltip(Loc.Get("scene.gizmos_menu_tooltip"))
                .OnClick(this, (p, _) => SceneView.GizmosWindow.Toggle(p));

            using (caret.Enter())
            {
                if (SceneView.GizmosWindow.IsOpenFor(this))
                    SceneView.GizmosWindow.Render(paper, font, "gv_gizmos_win", ControlHeight,
                        _renderSchedule.Invalidate);
            }
        }
    }

    // ================================================================
    //  Toolbar primitives
    // ================================================================

    private static void FrameDebuggerButton(Paper paper, float leftMargin = 0f)
        => paper.Box("gv_tb_frame_debugger").Width(24).Height(ControlHeight)
            .Margin(leftMargin, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .Hovered.BackgroundColor(Chrome.ToolbarHover).End()
            .Icon(paper, EditorIcons.Bug_I, EditorTheme.Ink300, size: 16f)
            .Tooltip("Opens the Frame Debugger")
            .OnClick(_ => OpenFrameDebuggerAndToggle());

    private static void IconToggle(Paper paper, Scribe.FontFile font, string id, IOrigamiIcon icon,
        bool active, string tooltip, Action onClick, float leftMargin = 0f)
        => paper.Box(id).Width(24).Height(ControlHeight)
            .Margin(leftMargin, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .BackgroundColor(active ? Chrome.ToolbarChecked : Color.Transparent)
            .Hovered.BackgroundColor(Chrome.ToolbarHover).End()
            .Icon(paper, icon, active ? EditorTheme.Ink500 : EditorTheme.Ink300, size: 16f)
            .Tooltip(tooltip)
            .OnClick(0, (_, _) => onClick());

    private static void TextToggle(Paper paper, Scribe.FontFile font, string id, string label,
        float width, bool active, string tooltip, Action onClick, float leftMargin = 0f)
        => paper.Box(id).Width(width).Height(ControlHeight)
            .Margin(leftMargin, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .BackgroundColor(active ? Chrome.ToolbarChecked : Color.Transparent)
            .Hovered.BackgroundColor(Chrome.ToolbarHover).End()
            .Text(label, font).TextColor(active ? EditorTheme.Ink500 : EditorTheme.Ink300)
            .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
            .Tooltip(tooltip)
            .OnClick(0, (_, _) => onClick());

    /// <summary>The installed toolbar popup uses a flat text label and a right-hand caret.</summary>
    private static void Menu(Paper paper, Scribe.FontFile font, string id, string label,
        float width, string tooltip, Action<ContextBuilder> build, bool enabled = true, float leftMargin = 0f)
    {
        using (paper.Row(id).Width(width).Height(ControlHeight).Padding(4, 3, 0, 0).RowBetween(0)
            .Margin(leftMargin, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .Hovered.BackgroundColor(enabled ? Chrome.ToolbarHover : Color.Transparent).End()
            .Tooltip(tooltip)
            .OnClick(0, (_, _) => { if (enabled) Origami.ContextMenu(
                (float)paper.PointerPos.X, (float)paper.PointerPos.Y, build); })
            .Enter())
        {
            paper.Box($"{id}_l").Width(UnitValue.Stretch()).Height(ControlHeight).IsNotInteractable()
                .Text(label, font).TextColor(enabled ? EditorTheme.Ink300 : EditorTheme.InkFaint)
                .FontSize(12f).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            paper.Box($"{id}_c").Width(12).Height(ControlHeight).IsNotInteractable()
                .Icon(paper, GameViewToolbarIcons.Get(2, paper.DpiScale),
                    enabled ? EditorTheme.Ink300 : Color.FromArgb(100, 255, 255, 255), size: 12f);
        }
    }

    // ================================================================
    //  Persistence
    // ================================================================

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        state["resolutionStateVersion"] = 1;
        state["mode"] = (int)_viewMode;
        state["display"] = _displayIndex;
        state["resolution"] = _resolutionIndex;
        if (_legacyZoomMultiplier is float legacyZoom)
            state["zoom"] = legacyZoom; // Preserve pre-scale-state layouts if saved before first view layout.
        else
            state["scale"] = _zoom;
        state["scaleIsDefault"] = _scaleFollowsDefault;
        state["panX"] = _viewPan.X;
        state["panY"] = _viewPan.Y;
        state["stats"] = _showStats;
        state["warnIfNoCameras"] = _warnIfNoCameras;
        state["clearEveryFrameInEditMode"] = _clearEveryFrameInEditMode;
        state["lowResolutionAspectRatios"] = _lowResolutionForAspectRatios;
        state["gizmos"] = _showGizmos;
        state["device"] = _deviceIndex;
        state["landscape"] = _landscape;
        state["orientation"] = (int)ResolvedSimulatorOrientation;
        state["safeArea"] = _showSafeArea;
        state["playFocusVersion"] = PlayFocusStateVersion;
        state["playFocus"] = (int)_playFocus;
        state["muted"] = EditorAudio.GameViewMuted;

        var customs = new System.Text.Json.Nodes.JsonArray();
        foreach (var (_, w, h) in _customResolutions)
        {
            var entry = new System.Text.Json.Nodes.JsonObject { ["w"] = w, ["h"] = h };
            customs.Add(entry);
        }
        state["customResolutions"] = customs;
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        if (state["mode"]?.GetValue<int>() is int mode && mode is 0 or 1)
            _viewMode = (GameViewMode)mode;
        if (state["display"]?.GetValue<int>() is int display && display >= 0 && display < MaxDisplays)
            _displayIndex = display;
        if (state["customResolutions"] is System.Text.Json.Nodes.JsonArray customs)
        {
            _customResolutions.Clear();
            foreach (var node in customs)
            {
                if (node is not System.Text.Json.Nodes.JsonObject o) continue;
                int w = o["w"]?.GetValue<int>() ?? 0;
                int h = o["h"]?.GetValue<int>() ?? 0;
                if (w >= 16 && h >= 16)
                    _customResolutions.Add(($"{w}x{h}", w, h));
            }
        }
        int resolutionStateVersion = state["resolutionStateVersion"]?.GetValue<int>() ?? 0;
        if (state["resolution"]?.GetValue<int>() is int resolution
            && resolution >= 0 && resolution < Resolutions.Length + _customResolutions.Count)
            _resolutionIndex = resolution == 0 && resolutionStateVersion < 1
                ? DefaultResolutionIndex
                : resolution;
        if (state["lowResolutionAspectRatios"]?.GetValue<bool>() is bool lowResolutionAspectRatios)
            _lowResolutionForAspectRatios = lowResolutionAspectRatios;
        if (state["device"]?.GetValue<int>() is int device
            && device >= 0 && device < GameViewDevices.All.Length)
            _deviceIndex = device;
        int registrationIndex = RegistrationIndex(this);
        bool hasCurrentPlayFocusState = state["playFocusVersion"]?.GetValue<int>() is int version
            && version >= PlayFocusStateVersion;
        if (state["playFocus"]?.GetValue<int>() is int focus && focus is 0 or 1 or 2)
        {
            // Before version 1 XEngine serialized one global value into every Game view. Keep that
            // value on the first view and migrate the remaining views to Unity's later-view default.
            PlayFocus = hasCurrentPlayFocusState || registrationIndex <= 0
                ? (PlayFocusMode)focus
                : PlayFocusMode.Unfocused;
        }
        else if (!hasCurrentPlayFocusState && registrationIndex > 0)
        {
            PlayFocus = PlayFocusMode.Unfocused;
        }

        if (state["scale"]?.GetValue<float>() is float scale && float.IsFinite(scale) && scale > 0f)
        {
            _zoom = scale;
            _scaleFollowsDefault = state["scaleIsDefault"]?.GetValue<bool>() ?? false;
            _legacyZoomMultiplier = null;
        }
        else if (state["zoom"]?.GetValue<float>() is float legacyZoom && float.IsFinite(legacyZoom))
        {
            _zoom = 0f;
            _legacyZoomMultiplier = Math.Clamp(legacyZoom, 0.25f, 5f);
            _scaleFollowsDefault = MathF.Abs(legacyZoom - 1f) < 0.0001f;
        }
        else
        {
            _zoom = 0f;
            _legacyZoomMultiplier = null;
            _scaleFollowsDefault = true;
        }
        _scaleRangeInitialized = false;
        _viewPan = new Float2(state["panX"]?.GetValue<float>() ?? _viewPan.X,
            state["panY"]?.GetValue<float>() ?? _viewPan.Y);
        _showStats = state["stats"]?.GetValue<bool>() ?? _showStats;
        _warnIfNoCameras = state["warnIfNoCameras"]?.GetValue<bool>() ?? true;
        _clearEveryFrameInEditMode = state["clearEveryFrameInEditMode"]?.GetValue<bool>() ?? true;
        _showGizmos = state["gizmos"]?.GetValue<bool>() ?? _showGizmos;
        _landscape = state["landscape"]?.GetValue<bool>() ?? _landscape;
        if (state["orientation"]?.GetValue<int>() is int savedOrient && savedOrient >= 1 && savedOrient <= 4)
        {
            _simOrientation = (ScreenOrientation)savedOrient;
            _landscape = GameViewDevice.IsLandscape(_simOrientation);
        }
        else
        {
            _simOrientation = _landscape ? ScreenOrientation.LandscapeLeft : ScreenOrientation.Portrait;
        }
        _showSafeArea = state["safeArea"]?.GetValue<bool>() ?? _showSafeArea;
        EditorAudio.GameViewMuted = state["muted"]?.GetValue<bool>() ?? EditorAudio.GameViewMuted;
    }
}
