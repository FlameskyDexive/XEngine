using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>
/// Controls hosted by the dockable Scene view toolbar overlays. Split out of
/// <see cref="SceneViewPanel"/> so the panel keeps to rendering and input.
/// </summary>
internal static class SceneViewToolbar
{
    private static OrigamiSceneViewStyle Chrome => EditorTheme.SceneViewChrome;
    private static float ControlHeight => Chrome.ControlHeight;
    private static Color ButtonNormal => Chrome.ButtonNormal;
    private static Color ButtonHover => Chrome.ButtonHover;
    private static Color ButtonChecked => Chrome.ButtonChecked;
    private static Color ButtonCheckedHover => Chrome.ButtonCheckedHover;
    internal static Color ButtonInk(bool active) => active
        ? (EditorTheme.IsLight ? EditorTheme.Ink500 : Color.White)
        : EditorTheme.Ink400;

    public static void Draw(Paper paper, Scribe.FontFile font, SceneViewPanel panel,
        SceneViewSettings settings, SceneOverlayHost overlays, float height)
    {
        using (paper.Row("sv_tb").Height(height)
            .Padding(Chrome.ToolbarPadding, Chrome.ToolbarPadding, 0, 0)
            .RowBetween(Chrome.ControlGap).BackgroundColor(Chrome.ToolbarBackground).Clip().Enter())
            DrawViewOptionsControls(paper, font, panel, settings, overlays, stretchSpacer: true);
    }

    /// <summary>The movable Unity 7 View Options toolbar group.</summary>
    public static void DrawViewOptionsBody(Paper paper, Scribe.FontFile font, SceneViewPanel panel,
        SceneViewSettings settings, SceneOverlayHost overlays)
    {
        // Auto width is required because this body is hosted inside SceneOverlay's Auto-width
        // horizontal toolbar; a default Stretch row collapses the entire group to ~34px and clips
        // the 2D, lighting, audio, FX, and gizmos controls.
        using (paper.Row("sv_view_options_body").Width(UnitValue.Auto).Height(ControlHeight).RowBetween(Chrome.ControlGap).Enter())
            DrawViewOptionsControls(paper, font, panel, settings, overlays, stretchSpacer: false);
    }

    private static void DrawViewOptionsControls(Paper paper, Scribe.FontFile font, SceneViewPanel panel,
        SceneViewSettings settings, SceneOverlayHost overlays, bool stretchSpacer)
    {
        paper.Box("sv_tb_2d").Width(32).Height(ControlHeight).Rounded(2)
            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .BackgroundColor(settings.Is2D ? ButtonChecked : ButtonNormal)
            .Hovered.BackgroundColor(settings.Is2D ? ButtonCheckedHover : ButtonHover).End()
            .Icon(paper, SceneToolbarControlIcons.Get(SceneToolbarControl.TwoD, settings.Is2D, paper.DpiScale),
                ButtonInk(settings.Is2D), size: 16f)
            .Tooltip(Loc.Get("scene.2d_tooltip"))
            .OnClick(0, (_, _) =>
            {
                settings.Is2D = !settings.Is2D;
                // Is2D temporarily overrides projection; keep the independent view-cube Iso choice.
                panel.InvalidateRender();
            });
        IconToggle(paper, "sv_tb_lighting",
            SceneToolbarControlIcons.GetLighting(settings.SceneLightingEnabled, paper.DpiScale),
            settings.SceneLightingEnabled, "Scene lighting", () =>
            {
                settings.SceneLightingEnabled = !settings.SceneLightingEnabled;
                panel.InvalidateRender();
            });
        IconToggle(paper, "sv_tb_audio",
            SceneToolbarControlIcons.Get(SceneToolbarControl.Audio, settings.AudioEnabled, paper.DpiScale),
            settings.AudioEnabled, Loc.Get("scene.audio_tooltip"), () =>
            {
                settings.AudioEnabled = !settings.AudioEnabled;
                ApplyAudio(settings);
            });
        FxDropdownToggle(paper, panel, settings);

        Divider(paper, "sv_tb_d4");

        GizmoDropdownToggle(paper, font, panel, settings);

        // Keep the overlay-menu action on the trailing edge of the fixed strip while keeping the
        // dockable overlay compact (a Stretch child inside Auto-width would collapse the toolbar).
        if (stretchSpacer)
            paper.Box("sv_tb_spacer");
        else
            paper.Box("sv_tb_spacer").Size(0, ControlHeight).IsNotInteractable();

        IconToggle(paper, "sv_tb_overlays", SceneViewIcons.Overlays, false,
            Loc.Get("overlay.menu"), () => Origami.ContextMenu(
                (float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
                {
                    menu.Header(Loc.Get("overlay.menu"));
                    foreach (var overlay in overlays.Overlays)
                    {
                        var captured = overlay;
                        menu.Toggle(overlay.Title, () => captured.Visible = !captured.Visible,
                            () => captured.Visible, enabled: overlay.IsAvailable?.Invoke() ?? true);
                    }
                    menu.Separator();
                    menu.Item(Loc.Get("overlay.reset_layout"), overlays.ResetLayout,
                        icon: EditorIcons.RotateLeft);
                }));
    }

    /// <summary>Common camera modes followed by the remembered debug split control.</summary>
    public static void DrawDrawModesBody(Paper paper, Scribe.FontFile font, SceneViewPanel panel,
        SceneViewSettings settings, IModal? parent = null)
    {
        bool wireframeSupported = Graphics.Device?.Capabilities.SupportsWireframeRasterization == true;
        string backendName = Graphics.Device?.Capabilities.BackendName ?? "No graphics device";
        string wireframeUnavailable = backendName.StartsWith("Vulkan", StringComparison.Ordinal)
            ? $"{backendName} does not expose Vulkan fillModeNonSolid; wireframe modes are disabled."
            : $"Wireframe rasterization is unavailable on {backendName}; wireframe modes are disabled.";
        using (paper.Row("sv_common_modes").Size(128, ControlHeight).RowBetween(0).Enter())
        {
            Common(SceneDrawModeIcon.Wireframe, SceneCommonDrawMode.Wireframe, "Wireframe Draw Mode", true, false,
                wireframeSupported, wireframeUnavailable);
            Common(SceneDrawModeIcon.ShadedWireframe, SceneCommonDrawMode.ShadedWireframe,
                "Shaded Wireframe Draw Mode", false, false, wireframeSupported, wireframeUnavailable);
            Common(SceneDrawModeIcon.Unlit, SceneCommonDrawMode.Unlit, "Unlit Draw Mode", false, false);
            Common(SceneDrawModeIcon.Shaded, SceneCommonDrawMode.Shaded, "Shaded Draw Mode", false, true);
        }

        bool debug = SceneViewSettings.IsDebugMode(settings.DrawMode);
        var debugSplit = paper.Row("sv_debug_split").Size(50, ControlHeight).RowBetween(0);
        using (debugSplit.Enter())
        {
            paper.Box("sv_debug_toggle").Size(32, ControlHeight).RoundedLeft(2)
                .BackgroundColor(debug ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(ButtonHover).End()
                .Icon(paper, SceneDrawModeIcons.Get(SceneDrawModeIcon.Debug, debug, paper.DpiScale), ButtonInk(debug), size: 16f)
                .Tooltip("Toggle last debug draw mode")
                .OnClick(0, (_, _) => { settings.ToggleLastDebugMode(); panel.InvalidateRender(); });
            var debugMenu = paper.Box("sv_debug_menu").Size(18, ControlHeight).RoundedRight(2)
                .BackgroundColor(debug ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(ButtonHover).End()
                .Icon(paper, SceneViewIcons.Caret, EditorTheme.InkDim, size: 12f)
                .Tooltip("Debug draw modes")
                .OnClick(panel, static (owner, _) => owner.DebugModePopup.Toggle());
            panel.DebugModePopup.Observe(paper, debugMenu, debugSplit, parent);
        }

        void Common(SceneDrawModeIcon icon, SceneCommonDrawMode mode, string tooltip, bool first, bool last,
            bool available = true, string? unavailableTooltip = null)
        {
            bool active = available && settings.IsCommonModeSelected(mode);
            var button = paper.Box(icon switch
                {
                    SceneDrawModeIcon.Wireframe => "sv_common_wireframe",
                    SceneDrawModeIcon.ShadedWireframe => "sv_common_shaded_wire",
                    SceneDrawModeIcon.Unlit => "sv_common_unlit",
                    _ => "sv_common_shaded",
                }).Size(32, ControlHeight)
                .BackgroundColor(active ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(active ? ButtonCheckedHover : ButtonHover).End()
                .Icon(paper, SceneDrawModeIcons.Get(icon, active, paper.DpiScale),
                    available ? ButtonInk(active) : Chrome.DisabledIcon, size: 16f)
                .Tooltip(available ? tooltip : unavailableTooltip ?? tooltip);
            if (available)
                button.OnClick(0, (_, _) => { settings.SelectCommonMode(mode); panel.InvalidateRender(); });
            if (first) button.RoundedLeft(2);
            if (last) button.RoundedRight(2);
        }
    }

    internal static IOrigamiIcon CollapsedDrawModeIcon(SceneViewSettings settings, float dpi)
        => SceneDrawModeIcons.Get(CollapsedDrawModeKind(settings), false, dpi);

    internal static SceneDrawModeIcon CollapsedDrawModeKind(SceneViewSettings settings)
        => settings.DrawMode switch
        {
            Runtime.Rendering.DebugViewMode.Wireframe when Graphics.Device?.Capabilities.SupportsWireframeRasterization == true
                => SceneDrawModeIcon.Wireframe,
            Runtime.Rendering.DebugViewMode.Wireframe
                => settings.SceneLightingEnabled ? SceneDrawModeIcon.Shaded : SceneDrawModeIcon.Unlit,
            Runtime.Rendering.DebugViewMode.ShadedWireframe when Graphics.Device?.Capabilities.SupportsWireframeRasterization == true
                => SceneDrawModeIcon.ShadedWireframe,
            Runtime.Rendering.DebugViewMode.ShadedWireframe => SceneDrawModeIcon.Shaded,
            Runtime.Rendering.DebugViewMode.Shaded => settings.SceneLightingEnabled ? SceneDrawModeIcon.Shaded : SceneDrawModeIcon.Unlit,
            _ => SceneDrawModeIcon.Debug,
        };

    /// <summary>Shared real handle settings, hosted by the independent horizontal overlay.</summary>
    public static void DrawToolSettingsBody(Paper paper, Scribe.FontFile font, SceneViewSettings settings)
    {
        Menu(paper, font, "sv_tb_pivot",
            Loc.Get(settings.Pivot == PivotMode.Center ? "scene.pivot_center" : "scene.pivot_pivot"),
            settings.Pivot == PivotMode.Center ? SceneViewIcons.Center : SceneViewIcons.Pivot,
            76f, Loc.Get("scene.pivot_tooltip"), menu =>
            {
                menu.Header(Loc.Get("scene.pivot"));
                menu.Item(Loc.Get("scene.pivot_center"), () => settings.Pivot = PivotMode.Center,
                    on: settings.Pivot == PivotMode.Center);
                menu.Item(Loc.Get("scene.pivot_pivot"), () => settings.Pivot = PivotMode.Pivot,
                    on: settings.Pivot == PivotMode.Pivot);
            });

        Menu(paper, font, "sv_tb_orient",
            Loc.Get(settings.Orientation == HandleOrientation.Local ? "scene.local" : "scene.global"),
            settings.Orientation == HandleOrientation.Local ? SceneViewIcons.Local : SceneViewIcons.Global,
            76f, Loc.Get("scene.orientation_tooltip"), menu =>
            {
                menu.Header(Loc.Get("scene.orientation"));
                menu.Item(Loc.Get("scene.local"), () => settings.Orientation = HandleOrientation.Local,
                    on: settings.Orientation == HandleOrientation.Local);
                menu.Item(Loc.Get("scene.global"), () => settings.Orientation = HandleOrientation.Global,
                    on: settings.Orientation == HandleOrientation.Global);
            });
    }

    /// <summary>Scene audio follows the toolbar toggle while the editor isn't playing.</summary>
    private static void ApplyAudio(SceneViewSettings settings)
    {
        EditorAudio.SceneViewAudible = settings.AudioEnabled;
        EditorAudio.Apply();
    }

    // ================================================================
    //  Independent Grid strip and supported settings content
    // ================================================================

    internal const float GridAndSnapWidth = 287;
    public static void DrawGridStrip(Paper paper, Scribe.FontFile font, SceneViewPanel panel,
        SceneViewSettings settings, IModal? parent = null)
    {
        using (paper.Row("sv_grid_strip").Size(GridAndSnapWidth, ControlHeight).RowBetween(0).Enter())
        {
            paper.Box("visibility").Size(32, ControlHeight).Margin(1, 0, 0, 0).RoundedLeft(2)
                .BackgroundColor(settings.ShowGrid ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(settings.ShowGrid ? ButtonCheckedHover : ButtonHover).End()
                .Icon(paper, SceneToolbarControlIcons.Get(SceneToolbarControl.Grid, settings.ShowGrid, paper.DpiScale), ButtonInk(settings.ShowGrid), size: 16)
                .Tooltip(Loc.Get("scene.show_grid"))
                .OnClick(panel, static (owner, _) => { owner.Settings.ShowGrid = !owner.Settings.ShowGrid; owner.InvalidateRender(); });
            using (paper.Box("size").Size(33, ControlHeight).Tooltip(Loc.Get("scene.grid_size")).Enter())
                DrawNumber(paper, "value", settings.GridSize,
                    value =>
                    {
                        if (panel.GridOverlay is not { Visible: true, Applicable: true } grid
                            || (parent == null ? grid.Collapsed : !Modal.Contains(parent))) return;
                        settings.GridSize = value; panel.InvalidateRender();
                    }, gridSize: true, toolbar: true, mixed: !settings.GridSizeLinked);
            var dropdown = paper.Box("settings").Size(16, ControlHeight).Margin(0, 1, 0, 0).RoundedRight(2)
                .BackgroundColor(ButtonNormal).Hovered.BackgroundColor(ButtonHover).End()
                .Icon(paper, SceneViewIcons.Caret, EditorTheme.Ink300, size: 12)
                .Tooltip(Loc.Get("overlay.grid_and_snap"))
                .OnClick(panel, static (owner, _) => owner.GridSettingsPopup.Toggle());
            panel.GridSettingsPopup.Observe(paper, dropdown, parent);
            Separator("grid-separator");
            SnapGroup("move", SceneToolbarControl.Increment, settings.MoveSnapEnabled, settings.MoveSnap,
                Loc.Get("scene.snap_move"), () => settings.MoveSnapEnabled = !settings.MoveSnapEnabled,
                value => settings.MoveSnap = Math.Clamp(value, 0f, EditorGridParameters.MaximumCellSize), delayed: true,
                mixed: !settings.MoveSnapLinked);
            Separator("snap-separator");
            SnapGroup("angle", SceneToolbarControl.Angle, settings.AngleSnapEnabled, settings.RotateSnap,
                Loc.Get("scene.snap_rotate"), () => settings.AngleSnapEnabled = !settings.AngleSnapEnabled,
                value => settings.RotateSnap = MathF.Max(.01f, value));
            SnapGroup("scale", SceneToolbarControl.Scale, settings.ScaleSnapEnabled, settings.ScaleSnap,
                Loc.Get("scene.snap_scale"), () => settings.ScaleSnapEnabled = !settings.ScaleSnapEnabled,
                value => settings.ScaleSnap = MathF.Max(.0001f, value));
        }

        bool CanEdit() => panel.GridOverlay is { Visible: true, Applicable: true } grid
            && (parent == null ? !grid.Collapsed : Modal.Contains(parent));
        void Separator(string id) => paper.Box(id).Size(2, ControlHeight).Margin(1, 0, 0, 0)
            .BackgroundColor(ButtonNormal).IsNotInteractable();
        void SnapGroup(string id, SceneToolbarControl icon, bool active, float value, string tooltip,
            Action toggle, Action<float> setter, bool delayed = false, bool mixed = false)
        {
            using (paper.Row(id).Size(66, ControlHeight).RowBetween(0).Enter())
            {
                paper.Box("toggle").Size(32, ControlHeight).Margin(1, 0, 0, 0).RoundedLeft(2)
                    .BackgroundColor(active ? ButtonChecked : ButtonNormal)
                    .Hovered.BackgroundColor(active ? ButtonCheckedHover : ButtonHover).End()
                    .Icon(paper, SceneToolbarControlIcons.Get(icon, active, paper.DpiScale), ButtonInk(active), size: 16)
                    .Tooltip(tooltip).OnClick(0, (_, _) => { if (CanEdit()) toggle(); });
                using (paper.Box("size").Size(33, ControlHeight).Tooltip(tooltip).Enter())
                    DrawNumber(paper, "value", value, number => { if (CanEdit()) setter(number); },
                        gridSize: false, toolbar: true, delayed: delayed, stripEnd: true, mixed: mixed);
            }
        }
    }

    public static void DrawGridSnapBody(Paper paper, Scribe.FontFile font, SceneViewPanel panel,
        SceneViewSettings settings, Func<bool>? canEdit = null)
    {
        LabeledToggle(paper, font, "sv_gs_grid", Loc.Get("scene.grid_display"), settings.ShowGrid, () =>
        {
            if (!CanEdit()) return;
            settings.ShowGrid = !settings.ShowGrid;
            panel.InvalidateRender();
        });
        LabeledToggle(paper, font, "sv_gs_closest", Loc.Get("scene.grid_closest_handle"),
            settings.ShowClosestGridToHandle, () =>
            {
                if (!CanEdit()) return;
                settings.ShowClosestGridToHandle = !settings.ShowClosestGridToHandle;
                panel.InvalidateRender();
            });
        DrawGridPlaneRow();
        DrawOpacityRow();
        DrawGridSizeRow();

        paper.Box("sv_gs_div").Height(1).Margin(0, 0, 1, 1)
            .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

        DrawVectorRow(paper, font, "sv_gs_move", Loc.Get("scene.snap_increment"), settings.MoveSnapSizes,
            (axis, value) => { if (CanEdit()) settings.SetMoveSnapAxis(axis, value); },
            linked: settings.MoveSnapLinked,
            toggleLinked: linked =>
            {
                if (!CanEdit()) return;
                settings.SetMoveSnapLinked(linked);
                panel.InvalidateRender();
            }, delayed: true);
        paper.Box("sv_gs_transform_heading").Height(16).Margin(0, 0, 0, 0).IsNotInteractable()
            .Text(Loc.Get("scene.grid_transform"), font).TextColor(EditorTheme.Ink300)
            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();
        DrawVectorRow(paper, font, "sv_gs_position", Loc.Get("scene.grid_position"), settings.GridPosition,
            (axis, value) =>
            {
                if (!CanEdit()) return;
                settings.SetGridPosition(WithComponent(settings.GridPosition, axis, value));
                panel.InvalidateRender();
            }, delayed: true);
        DrawVectorRow(paper, font, "sv_gs_rotation", Loc.Get("scene.grid_rotation"), settings.GridRotation,
            (axis, value) =>
            {
                if (!CanEdit()) return;
                settings.SetGridRotation(WithComponent(settings.GridRotation, axis, value));
                panel.InvalidateRender();
            }, delayed: true);
        DrawGridTransformActions();

        bool CanEdit() => canEdit == null || canEdit();

        void DrawGridPlaneRow()
        {
            using (paper.Row("sv_gs_plane").Height(22).RowBetween(4).Enter())
            {
                Label(paper, font, "sv_gs_plane_l", Loc.Get("scene.grid_plane"));
                using (paper.Row("sv_gs_plane_buttons").Width(180).Height(22).RowBetween(0)
                    .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                {
                    AxisButton(0, "X"); AxisButton(1, "Y"); AxisButton(2, "Z");
                }
            }
        }

        void AxisButton(int axis, string label)
        {
            bool selected = (int)settings.GridPlane == axis;
            paper.Box($"sv_gs_plane_{label}").Width(60).Height(22)
                .BackgroundColor(selected ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(selected ? ButtonCheckedHover : ButtonHover).End()
                .Text(label, font).TextColor(selected ? EditorTheme.Ink500 : EditorTheme.Ink300)
                .FontSize(12).Alignment(TextAlignment.MiddleCenter)
                .OnClick(0, (_, _) =>
                {
                    if (!CanEdit()) return;
                    settings.GridPlane = (EditorGridAxis)axis;
                    panel.InvalidateRender();
                });
        }

        void DrawOpacityRow()
        {
            using (paper.Row("sv_gs_opacity").Height(22).RowBetween(6).Enter())
            {
                Label(paper, font, "sv_gs_opacity_l", Loc.Get("scene.grid_opacity"));
                using (paper.Box("sv_gs_opacity_slider").Width(160).Height(22)
                    .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                    Origami.IntSlider(paper, "sv_gs_opacity_v", (int)MathF.Round(settings.GridOpacity * 100f),
                        value => { if (CanEdit()) { settings.SetGridOpacity(value / 100f); panel.InvalidateRender(); } }, 0, 100)
                        .Small().Width(UnitValue.Stretch()).ShowValue(true).Show();
            }
        }

        void DrawGridSizeRow()
        {
            DrawVectorRow(paper, font, "sv_gs_size", Loc.Get("scene.grid_size"), settings.GridSizes,
                (axis, value) =>
                {
                    if (!CanEdit()) return;
                    settings.SetGridSizeAxis(axis, value);
                    panel.InvalidateRender();
                },
                linked: settings.GridSizeLinked,
                toggleLinked: linked =>
                {
                    if (!CanEdit()) return;
                    settings.SetGridSizeLinked(linked);
                    panel.InvalidateRender();
                },
                delayed: true);
        }

        void DrawGridTransformActions()
        {
            using (paper.Row("sv_gs_copy_active_row").Height(20).Enter())
            {
                Origami.Button(paper, "sv_gs_copy_active", Loc.Get("scene.grid_copy_active"), () =>
                {
                    if (CanEdit() && settings.CopyGridTransformFromActiveObject()) panel.InvalidateRender();
                }).Small().Width(UnitValue.Stretch()).Disabled(Selection.GetActiveAs<XEngine.Runtime.GameObject>() == null).Show();
            }
            using (paper.Row("sv_gs_transform_actions").Height(20).RowBetween(4).Enter())
            {
                Origami.Button(paper, "sv_gs_apply_last", Loc.Get("scene.grid_apply_last"), () =>
                {
                    if (!CanEdit()) return;
                    settings.ApplyLastCustomGrid();
                    panel.InvalidateRender();
                }).Small().Width(UnitValue.Stretch()).Disabled(!settings.CanApplyLastCustomGrid).Show();
                Origami.Button(paper, "sv_gs_reset_world", Loc.Get("scene.grid_reset_world"), () =>
                {
                    if (!CanEdit()) return;
                    settings.ResetGridToWorld();
                    panel.InvalidateRender();
                }).Small().Width(UnitValue.Stretch()).Disabled(!settings.CanResetGridToWorld).Show();
            }
        }
    }

    private static void DrawVectorRow(Paper paper, Scribe.FontFile font, string id, string label,
        Float3 value, Action<int, float> setter, bool delayed, bool? linked = null,
        Action<bool>? toggleLinked = null)
    {
        using (paper.Row(id).Height(22).RowBetween(3).Enter())
        {
            paper.Box($"{id}_l").Width(132).Height(22).IsNotInteractable()
                .Text(label, font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            if (linked is { } isLinked && toggleLinked != null)
            {
                paper.Box($"{id}_link").Width(18).Height(22)
                    .Icon(paper, isLinked ? EditorIcons.Link_I : EditorIcons.LinkSlash_I,
                        isLinked ? EditorTheme.Ink500 : EditorTheme.Ink300, size: 14)
                    .Tooltip(Loc.Get(isLinked ? "scene.grid_unlink_axes" : "scene.grid_link_axes"))
                    .OnClick(0, (_, _) => toggleLinked(!isLinked));
            }
            DrawAxisLabel("x");
            DrawAxisField("x", value.X, 0, disabled: false);
            DrawAxisLabel("y");
            DrawAxisField("y", value.Y, 1, disabled: linked == true);
            DrawAxisLabel("z");
            DrawAxisField("z", value.Z, 2, disabled: linked == true);
        }

        void DrawAxisLabel(string axisName)
            => paper.Box($"{id}_{axisName}_label").Width(10).Height(22).IsNotInteractable()
                .Text(axisName.ToUpperInvariant(), font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter).TextTruncate();

        void DrawAxisField(string axisName, float axisValue, int axis, bool disabled)
        {
            using (paper.Box($"{id}_{axisName}").Width(UnitValue.Stretch()).Height(22).Enter())
                DrawNumber(paper, "value", axisValue, number => setter(axis, number),
                    gridSize: false, delayed: delayed, disabled: disabled);
        }
    }

    private static Float3 WithComponent(Float3 value, int axis, float component) => axis switch
    {
        0 => new Float3(component, value.Y, value.Z),
        1 => new Float3(value.X, component, value.Z),
        _ => new Float3(value.X, value.Y, component),
    };

    private static void LabeledToggle(Paper paper, Scribe.FontFile font, string id, string label,
        bool value, Action onClick)
    {
        using (paper.Row(id).Height(22).RowBetween(6).Enter())
        {
            Label(paper, font, $"{id}_l", label);
            using (paper.Box($"{id}_c").Width(16).Height(22)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                Origami.Checkbox(paper, $"{id}_sw", value, _ => onClick()).Small().NoLabel().Show();
        }
    }

    private static void LabeledNumber(Paper paper, Scribe.FontFile font, string id, string label,
        float value, Action<float> setter, bool gridSize = false)
    {
        using (paper.Row(id).Height(24).RowBetween(6).Enter())
        {
            Label(paper, font, $"{id}_l", label);
            using (paper.Box($"{id}_c").Width(64).Height(ControlHeight)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                DrawNumber(paper, $"{id}_v", value, setter, gridSize);
        }
    }

    private static void Label(Paper paper, Scribe.FontFile font, string id, string text)
        => paper.Box(id).Width(UnitValue.Stretch()).Height(22)
            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
            .Text(text, font).TextColor(EditorTheme.Ink300)
            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();

    // ================================================================
    //  Toolbar primitives
    // ================================================================

    private static void Divider(Paper paper, string id)
        => paper.Box(id).Width(1).Height(14).Margin(3, 3, UnitValue.StretchOne, UnitValue.StretchOne)
            .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

    private static void IconToggle(Paper paper, string id, IOrigamiIcon icon,
        bool active, string tooltip, Action onClick, Color? checkedHover = null)
    {
        Color color = active ? (EditorTheme.IsLight ? EditorTheme.Ink500 : Color.White) : EditorTheme.Ink300;
        paper.Box(id).Width(32).Height(ControlHeight).Rounded(2)
            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .BackgroundColor(active ? ButtonChecked : ButtonNormal)
            .Hovered.BackgroundColor(active ? checkedHover ?? ButtonCheckedHover : ButtonHover).End()
            .Icon(paper, icon, color, size: 16f)
            .Tooltip(tooltip)
            .OnClick(0, (_, _) => onClick());
    }

    /// <summary>Unity 7 split FX control: the main segment toggles scene image effects; the caret opens its menu.</summary>
    private static void FxDropdownToggle(Paper paper, SceneViewPanel panel, SceneViewSettings settings)
    {
        bool active = settings.EffectsEnabled;
        using (paper.Row("sv_tb_fx").Size(44, ControlHeight).RowBetween(0).Rounded(2).Enter())
        {
            paper.Box("sv_tb_fx_main").Size(32, ControlHeight).RoundedLeft(2)
                .BackgroundColor(active ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(active ? ButtonCheckedHover : ButtonHover).End()
                .Icon(paper, SceneToolbarControlIcons.Get(SceneToolbarControl.Effects, active, paper.DpiScale),
                    active ? EditorTheme.Ink500 : EditorTheme.Ink300, size: 16f)
                .Tooltip(Loc.Get("scene.fx_tooltip"))
                .OnClick(0, (_, _) =>
                {
                    settings.EffectsEnabled = !settings.EffectsEnabled;
                    panel.InvalidateRender();
                });

            paper.Box("sv_tb_fx_menu").Size(12, ControlHeight).RoundedRight(2)
                .BackgroundColor(active ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(active ? ButtonCheckedHover : ButtonHover).End()
                .Icon(paper, SceneViewIcons.Caret, EditorTheme.InkDim, size: 12f)
                .Tooltip("Scene FX options")
                .OnClick(0, (_, _) => Origami.ContextMenu(
                    (float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
                    {
                        menu.Header("Scene FX");
                        menu.Toggle("Skybox", panel.ToggleShowBackground,
                            () => panel.Settings.ShowBackground);
                        menu.Toggle("Scene Image Effects",
                            () =>
                            {
                                settings.EffectsEnabled = !settings.EffectsEnabled;
                                panel.InvalidateRender();
                            },
                            () => settings.EffectsEnabled);
                        menu.Separator();
                        menu.Toggle("Always Refresh",
                            () =>
                            {
                                settings.AlwaysRefresh = !settings.AlwaysRefresh;
                                panel.InvalidateRender();
                                EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
                            },
                            () => settings.AlwaysRefresh);
                    }));
        }
    }

    /// <summary>Unity 7 dropdown-toggle: the text toggle controls Gizmos and the caret opens filters.</summary>
    private static void GizmoDropdownToggle(Paper paper, Scribe.FontFile font, SceneViewPanel panel, SceneViewSettings settings)
    {
        bool active = settings.ShowGizmos;
        using (paper.Row("sv_tb_gizmos").Size(62, ControlHeight).RowBetween(0).Rounded(2).Enter())
        {
            paper.Box("sv_tb_gizmos_on").Size(50, ControlHeight).RoundedLeft(2)
                .BackgroundColor(active ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(active ? ButtonCheckedHover : ButtonHover).End()
                .Text(Loc.Get("scene.gizmos"), font).TextColor(ButtonInk(active)).FontSize(12f)
                .Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get("scene.gizmos_toggle_tooltip"))
                .OnClick(0, (_, _) =>
                {
                    settings.ShowGizmos = !settings.ShowGizmos;
                    panel.InvalidateRender();
                });

            var caret = paper.Box("sv_tb_gizmos_dd").Size(12, ControlHeight).RoundedRight(2)
                .BackgroundColor(active ? ButtonChecked : ButtonNormal)
                .Hovered.BackgroundColor(active ? ButtonCheckedHover : ButtonHover).End()
                .Icon(paper, SceneViewIcons.Caret, EditorTheme.InkDim, size: 12f)
                .Tooltip(Loc.Get("scene.gizmos_menu_tooltip"))
                .OnClick(panel, (p, _) => GizmosWindow.Toggle(p));

            using (caret.Enter())
            {
                if (GizmosWindow.IsOpenFor(panel))
                    GizmosWindow.Render(paper, font, "sv_gizmos_win", ControlHeight,
                        panel.InvalidateRender);
            }
        }
    }

    /// <summary>Compact Scene overlay toolbar dropdown; the full overlay grouping is separate.</summary>
    private static void Menu(Paper paper, Scribe.FontFile font, string id, string label, IOrigamiIcon icon,
        float width, string tooltip, Action<ContextBuilder> build)
    {
        // A sixteen-pixel state icon must not steal the label's intrinsic width.
        width = MathF.Max(width, MathF.Ceiling(paper.MeasureText(label, 12f, font, 0).X) + 39f);
        using (paper.Row(id).Width(width).Height(ControlHeight).Rounded(2).Padding(3, 4, 0, 0).RowBetween(2)
            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .BackgroundColor(ButtonNormal)
            .Hovered.BackgroundColor(ButtonHover).End()
            .Tooltip(tooltip)
            .OnClick(0, (_, _) => Origami.ContextMenu(
                (float)paper.PointerPos.X, (float)paper.PointerPos.Y, build))
            .Enter())
        {
            paper.Box($"{id}_i").Width(16).Height(ControlHeight).IsNotInteractable()
                .Icon(paper, icon, EditorTheme.Ink300, size: 16f);
            paper.Box($"{id}_l").Width(UnitValue.Stretch()).Height(ControlHeight).IsNotInteractable()
                .Text(label, font).TextColor(EditorTheme.Ink400)
                .FontSize(12f).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            paper.Box($"{id}_c").Width(12).Height(ControlHeight).IsNotInteractable()
                .Icon(paper, SceneViewIcons.Caret, EditorTheme.InkDim, size: 12f);
        }
    }

    private static void Number(Paper paper, string id, float value, float width, string tooltip,
        Action<float> setter, bool gridSize = false)
    {
        using (paper.Box(id).Width(width).Height(ControlHeight)
            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Tooltip(tooltip).Enter())
            DrawNumber(paper, $"{id}_v", value, setter, gridSize);
    }

    private static void DrawNumber(Paper paper, string id, float value, Action<float> setter, bool gridSize,
        bool toolbar = false, bool delayed = false, bool stripEnd = false, bool mixed = false, bool disabled = false)
    {
        var field = Origami.NumericField(paper, id, value, number => { if (float.IsFinite(number)) setter(number); })
            .Width(UnitValue.Stretch()).Height(ControlHeight).Format("0.###").Stepper(false);
        field.Validator(static number => (float.IsFinite(number), null));
        if (gridSize || delayed) field.Delayed();
        if (delayed) field.IgnoreTab();
        if (toolbar) field.Toolbar(stripEnd: stripEnd);
        if (mixed) field.MixedValue();
        if (disabled) field.Disabled();
        field.Show();
    }

}
