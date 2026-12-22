// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Complete visual configuration for an Origami widget tree.
///
/// <para>Colour structure mirrors the host editor's theme: a Neutral surface ramp,
/// branded ramps (<see cref="Primary"/>, <see cref="Blue"/>, <see cref="Red"/>,
/// <see cref="Green"/>, <see cref="Amber"/>), and a foreground/text ramp
/// (<see cref="Ink"/>). <see cref="OrigamiVariant"/> picks which surface ramp a
/// widget reads via <see cref="Get(OrigamiVariant)"/>.</para>
///
/// <para>Apply globally with <see cref="Origami.SetTheme"/>; scope to a region with
/// <see cref="Origami.PushTheme"/>.</para>
/// </summary>
public sealed class OrigamiTheme
{
    // ── Surface ramps (7 stops each, dark → light) ──────────────────

    /// <summary>Neutral grayscale ramp — backgrounds, panels, default surfaces.</summary>
    public OrigamiRamp Neutral = null!;

    /// <summary>Brand ramp — used by the <see cref="OrigamiVariant.Primary"/> variant.</summary>
    public OrigamiRamp Primary = null!;

    /// <summary>Blue ramp — used by the <see cref="OrigamiVariant.Info"/> variant.</summary>
    public OrigamiRamp Blue = null!;

    /// <summary>Red ramp — used by the <see cref="OrigamiVariant.Danger"/> variant.</summary>
    public OrigamiRamp Red = null!;

    /// <summary>Green ramp — used by the <see cref="OrigamiVariant.Success"/> variant.</summary>
    public OrigamiRamp Green = null!;

    /// <summary>Amber ramp — used by the <see cref="OrigamiVariant.Warning"/> variant.</summary>
    public OrigamiRamp Amber = null!;

    // ── Foreground ──────────────────────────────────────────────────

    /// <summary>
    /// Text/foreground ramp. Same shape as the surface ramps so widgets read it uniformly.
    /// Conventions: <c>C100</c> dimmest (rarely used as text), <c>C300</c> muted/disabled,
    /// <c>C500</c> primary labels, <c>C600</c>/<c>C700</c> "extra bright" emphasis (typically
    /// used for hover/focused text on dark surfaces).
    /// </summary>
    public OrigamiRamp Ink = null!;

    // ── Semantic surface / state colours ────────────────────────────
    // Surfaces and borders that aren't a single ramp stop. Explicit (not ramp-derived) so a host can
    // retint them independently; the accent-tinted states are computed off Primary so they follow it.

    /// <summary>Inset fill for toolbars, headers, tag pills and chrome within a panel.</summary>
    public Color Glass;

    /// <summary>Inset fill for text / numeric / dropdown fields (darker than <see cref="Glass"/>).</summary>
    public Color Field;

    /// <summary>Menu / dropdown / popover surface — more opaque than panels so it reads over anything.</summary>
    public Color Popover;

    /// <summary>Optional desktop popup-menu presentation. Null preserves the
    /// standalone menu geometry, palette and persistent toggle behavior.</summary>
    public OrigamiMenuStyle? Menus;

    /// <summary>Opt-in checkbox chrome and default boolean presentation for editor hosts.</summary>
    public OrigamiCheckboxStyle? Checkboxes;
    public IOrigamiCheckboxIcons? CheckboxIcons;
    /// <summary>Optional host-supplied disclosure images for Foldout controls.</summary>
    public IOrigamiFoldoutIcons? FoldoutIcons;
    public OrigamiSegmentedTabStyle? SegmentedTabs;
    /// <summary>Optional compact closed popup fields. Null preserves standalone triggers.</summary>
    public OrigamiPopupFieldStyle? PopupFields;
    public IOrigamiPopupIcons? PopupIcons;
    /// <summary>Optional open dropdown list presentation. Null retains standalone rows.</summary>
    public OrigamiPopupListStyle? PopupLists;

    /// <summary>Dock tab-bar strip and the shell toolbar band (near-black in Unity 6 dark; the active
    /// tab on it reads as the brightest surface).</summary>
    public Color TabStrip;

    /// <summary>Active dock tab fill — sits on <see cref="TabStrip"/> and reads lighter than it.</summary>
    public Color TabActive;
    /// <summary>Optional host-owned Dock tab state colors. Null preserves standalone fallback behavior.</summary>
    public OrigamiDockTabStyle? DockTabs;
    public OrigamiDockTabScrollStyle? DockTabScroll;
    /// <summary>Optional host-owned Project content grid/list state colors.</summary>
    public OrigamiProjectContentStyle? ProjectContent;
    /// <summary>Optional host-owned Hierarchy tree/chrome state colors.</summary>
    public OrigamiHierarchyStyle? Hierarchy;
    /// <summary>Optional host-owned Scene view toolbar/chrome style.</summary>
    public OrigamiSceneViewStyle? SceneView;
    /// <summary>Optional host-owned Game view toolbar/chrome style.</summary>
    public OrigamiGameViewStyle? GameView;
    /// <summary>Optional host-owned Console toolbar/list/detail chrome style.</summary>
    public OrigamiConsoleStyle? Console;
    /// <summary>Optional host-owned Animation/Animator/timeline and preview chrome style.</summary>
    public OrigamiAnimationChromeStyle? AnimationChrome;
    /// <summary>Optional host-owned asset Inspector section, preview and empty-state chrome.</summary>
    public OrigamiAssetInspectorStyle? AssetInspector;
    /// <summary>Optional host-owned Project Settings and Package Manager chrome.</summary>
    public OrigamiSettingsChromeStyle? SettingsChrome;

    /// <summary>Soft hairline border / divider (very low alpha).</summary>
    public Color BorderSoft;

    /// <summary>Stronger border for focused / emphasised edges (e.g. popover outlines).</summary>
    public Color BorderStrong;

    /// <summary>Drop-shadow colour for popovers, dropdowns and modals.</summary>
    public Color Shadow;

    /// <summary>Row / control hover overlay.</summary>
    public Color Hover;

    /// <summary>Selected / active fill (hierarchy, lists, toggles).</summary>
    public Color Selected;

    /// <summary>Optional focused/inactive collection selection presentation.</summary>
    public OrigamiSelectionStyle? SelectionStyle;

    /// <summary>Opt in to target mode badges in the drag ghost. Standalone defaults stay unchanged.</summary>
    public bool DragFeedback;

    public Color SelectionBackground(bool focused) => !focused && SelectionStyle is { } style
        ? style.InactiveBackground : Selected;

    public Color SelectionText(bool focused) => SelectionStyle is { } style
        ? (focused ? style.ActiveText : style.InactiveText) : Ink.C600;

    /// <summary>Odd-row zebra stripe fill for trees that opt in via <c>ZebraStripes()</c>.</summary>
    public Color RowAlt;

    /// <summary>Even-row zebra stripe fill. Paired with <see cref="RowAlt"/>.</summary>
    public Color RowEven;

    /// <summary>Return <paramref name="c"/> with a new alpha (0-255). Handy for state overlays.</summary>
    public static Color WithAlpha(Color c, int a) => Color.FromArgb(a, c.R, c.G, c.B);

    // ── Sizing / icons / font ───────────────────────────────────────

    public OrigamiMetrics Metrics = new();
    public OrigamiIcons Icons = new();

    /// <summary>Regular (400) weight face. Widgets fall back to this when a heavier weight is unset.</summary>
    public XEngine.Scribe.FontFile? Font;

    /// <summary>Medium (500) weight face. Optional — falls back to <see cref="Font"/>.</summary>
    public XEngine.Scribe.FontFile? FontMedium;

    /// <summary>Semi-bold (600) weight face. Optional — falls back to Medium then <see cref="Font"/>.</summary>
    public XEngine.Scribe.FontFile? FontSemiBold;

    /// <summary>Bold (700) weight face. Optional — falls back to SemiBold, Medium, then <see cref="Font"/>.</summary>
    public XEngine.Scribe.FontFile? FontBold;

    /// <summary>Monospace face for value/code fields (numeric, vector, color, hex). Falls back to <see cref="Font"/>.</summary>
    public XEngine.Scribe.FontFile? FontMono;
    /// <summary>Resolved monospace face, or the regular face if none supplied.</summary>
    public XEngine.Scribe.FontFile? Mono => FontMono ?? Font;

    /// <summary>Resolved medium (500) weight, or the regular face if none supplied.</summary>
    public XEngine.Scribe.FontFile? Medium => FontMedium ?? Font;

    /// <summary>Resolved semi-bold (600) weight, or the closest lighter face supplied.</summary>
    public XEngine.Scribe.FontFile? SemiBold => FontSemiBold ?? FontMedium ?? Font;

    /// <summary>Resolved bold (700) weight, or the closest lighter face supplied.</summary>
    public XEngine.Scribe.FontFile? Bold => FontBold ?? FontSemiBold ?? FontMedium ?? Font;

    /// <summary>
    /// Map a variant to its surface ramp. <see cref="OrigamiVariant.Default"/> and
    /// <see cref="OrigamiVariant.Subtle"/> both point at <see cref="Neutral"/>; widgets
    /// distinguish Subtle by treating low ramp stops as transparent (typically suppressing
    /// the idle background entirely).
    /// </summary>
    public OrigamiRamp Get(OrigamiVariant variant) => variant switch
    {
        OrigamiVariant.Primary => Primary,
        OrigamiVariant.Info => Blue,
        OrigamiVariant.Danger => Red,
        OrigamiVariant.Success => Green,
        OrigamiVariant.Warning => Amber,
        OrigamiVariant.Subtle => Neutral,
        _ => Neutral,
    };

    public OrigamiTheme Clone() => new()
    {
        Neutral = Neutral.Clone(),
        Primary = Primary.Clone(),
        Blue = Blue.Clone(),
        Red = Red.Clone(),
        Green = Green.Clone(),
        Amber = Amber.Clone(),
        Ink = Ink.Clone(),
        Glass = Glass,
        Field = Field,
        Popover = Popover,
        Menus = Menus,
        Checkboxes = Checkboxes,
        CheckboxIcons = CheckboxIcons,
        FoldoutIcons = FoldoutIcons,
        SegmentedTabs = SegmentedTabs,
        PopupFields = PopupFields,
        PopupIcons = PopupIcons,
        PopupLists = PopupLists,
        TabStrip = TabStrip,
        TabActive = TabActive,
        DockTabs = DockTabs,
        DockTabScroll = DockTabScroll,
        ProjectContent = ProjectContent,
        Hierarchy = Hierarchy,
        SceneView = SceneView,
        GameView = GameView,
        Console = Console,
        AnimationChrome = AnimationChrome,
        AssetInspector = AssetInspector,
        SettingsChrome = SettingsChrome,
        BorderSoft = BorderSoft,
        BorderStrong = BorderStrong,
        Shadow = Shadow,
        Hover = Hover,
        Selected = Selected,
        SelectionStyle = SelectionStyle,
        DragFeedback = DragFeedback,
        RowAlt = RowAlt,
        RowEven = RowEven,
        Metrics = Metrics.Clone(),
        Icons = Icons.Clone(),
        Font = Font,
        FontMedium = FontMedium,
        FontSemiBold = FontSemiBold,
        FontBold = FontBold,
        FontMono = FontMono,
    };

    /// <summary>
    /// Linearly interpolate the lerpable parts (ramps, ink, metrics) between two themes.
    /// Non-lerpable members (font, icons) snap to <paramref name="b"/> at the start of the
    /// transition.
    /// </summary>
    public static OrigamiTheme Lerp(OrigamiTheme a, OrigamiTheme b, float t) => new()
    {
        Neutral = OrigamiRamp.Lerp(a.Neutral, b.Neutral, t),
        Primary = OrigamiRamp.Lerp(a.Primary, b.Primary, t),
        Blue = OrigamiRamp.Lerp(a.Blue, b.Blue, t),
        Red = OrigamiRamp.Lerp(a.Red, b.Red, t),
        Green = OrigamiRamp.Lerp(a.Green, b.Green, t),
        Amber = OrigamiRamp.Lerp(a.Amber, b.Amber, t),
        Ink = OrigamiRamp.Lerp(a.Ink, b.Ink, t),
        Glass = OrigamiRamp.LerpColor(a.Glass, b.Glass, t),
        Field = OrigamiRamp.LerpColor(a.Field, b.Field, t),
        Popover = OrigamiRamp.LerpColor(a.Popover, b.Popover, t),
        Menus = OrigamiMenuStyle.Lerp(a.Menus, b.Menus, t),
        Checkboxes = OrigamiCheckboxStyle.Lerp(a.Checkboxes, b.Checkboxes, t),
        CheckboxIcons = b.CheckboxIcons,
        FoldoutIcons = b.FoldoutIcons,
        SegmentedTabs = b.SegmentedTabs,
        PopupFields = OrigamiPopupFieldStyle.Lerp(a.PopupFields, b.PopupFields, t),
        PopupIcons = t < .5f ? a.PopupIcons : b.PopupIcons,
        PopupLists = OrigamiPopupListStyle.Lerp(a.PopupLists, b.PopupLists, t),
        TabStrip = OrigamiRamp.LerpColor(a.TabStrip, b.TabStrip, t),
        TabActive = OrigamiRamp.LerpColor(a.TabActive, b.TabActive, t),
        DockTabs = OrigamiDockTabStyle.Lerp(a.DockTabs, b.DockTabs, t),
        DockTabScroll = t < .5f ? a.DockTabScroll : b.DockTabScroll,
        ProjectContent = OrigamiProjectContentStyle.Lerp(a.ProjectContent, b.ProjectContent, t),
        Hierarchy = OrigamiHierarchyStyle.Lerp(a.Hierarchy, b.Hierarchy, t),
        SceneView = OrigamiSceneViewStyle.Lerp(a.SceneView, b.SceneView, t),
        GameView = OrigamiGameViewStyle.Lerp(a.GameView, b.GameView, t),
        Console = OrigamiConsoleStyle.Lerp(a.Console, b.Console, t),
        AnimationChrome = OrigamiAnimationChromeStyle.Lerp(a.AnimationChrome, b.AnimationChrome, t),
        AssetInspector = OrigamiAssetInspectorStyle.Lerp(a.AssetInspector, b.AssetInspector, t),
        SettingsChrome = OrigamiSettingsChromeStyle.Lerp(a.SettingsChrome, b.SettingsChrome, t),
        BorderSoft = OrigamiRamp.LerpColor(a.BorderSoft, b.BorderSoft, t),
        BorderStrong = OrigamiRamp.LerpColor(a.BorderStrong, b.BorderStrong, t),
        Shadow = OrigamiRamp.LerpColor(a.Shadow, b.Shadow, t),
        Hover = OrigamiRamp.LerpColor(a.Hover, b.Hover, t),
        Selected = OrigamiRamp.LerpColor(a.Selected, b.Selected, t),
        SelectionStyle = OrigamiSelectionStyle.Lerp(a.SelectionStyle, b.SelectionStyle, t),
        DragFeedback = b.DragFeedback,
        RowAlt = OrigamiRamp.LerpColor(a.RowAlt, b.RowAlt, t),
        RowEven = OrigamiRamp.LerpColor(a.RowEven, b.RowEven, t),
        Metrics = OrigamiMetrics.Lerp(a.Metrics, b.Metrics, t),
        FontMedium = b.FontMedium,
        FontSemiBold = b.FontSemiBold,
        FontBold = b.FontBold,
        FontMono = b.FontMono,
        Icons = b.Icons,
        Font = b.Font,
    };

    /// <summary>
    /// Standalone defaults — Unity 7.0 Beta (7000.0.0b1) DefaultCommonDark USS palette:
    /// obsidian #141414 shell/tab-strip, #323232 panel bodies &amp; active tabs, #282828 zebra/secondary,
    /// #232323 inputs, #505050 buttons, #0E548A selection blue, #191919 dark popups.
    /// </summary>
    public static OrigamiTheme CreateDefaults() => CreateUnity7Dark();

    /// <summary>Unity 7.0 Beta (7000.0.0b1) DefaultCommonDark palette.</summary>
    public static OrigamiTheme CreateUnity7Dark() => new()
    {
        // Neutral: C100 void/border #141414, C200 input/track #232323, C300 titlebar #3E3E3E,
        // C400 body #323232, C500 raised/hover #3C3C3C, C600 button #505050, C700 button-hover #646464.
        Neutral = Ramp("#141414", "#232323", "#3E3E3E", "#323232", "#3C3C3C", "#505050", "#646464"),
        // Primary = Unity 7.0 Beta highlight blue (#0E548A at C500, focus border #68AEE2 at C700).
        Primary = Ramp("#07243D", "#0A3354", "#0C436F", "#0D4C7D", "#0E548A", "#2C70A8", "#68AEE2"),
        Blue = Ramp("#1A2A3D", "#1E3354", "#26487A", "#2F5C9D", "#3A71D1", "#5588DD", "#7DA0FF"),
        Red = Ramp("#3A1414", "#5A1818", "#8C1E1E", "#B02020", "#D32222", "#E55353", "#F09090"),
        Green = Ramp("#0F1F15", "#162C20", "#1F4530", "#2D6446", "#4ADE80", "#78E6A0", "#AAF0C3"),
        Amber = Ramp("#1F1804", "#3A2A08", "#6E5208", "#B38A04", "#F4BC02", "#FCD040", "#FAE080"),
        // Ink: C300 muted #A6A6A6, C400 window-text #BDBDBD, C500 default-text #D2D2D2, C600 button #DCDCDC.
        Ink = Ramp("#5A5A5A", "#7A7A7A", "#A6A6A6", "#BDBDBD", "#D2D2D2", "#DCDCDC", "#FFFFFF"),

        Glass = Hex("#3E3E3E"),
        Field = Hex("#232323"),
        Popover = Hex("#191919"),
        TabStrip = Hex("#141414"),
        TabActive = Hex("#323232"),
        DockTabs = new OrigamiDockTabStyle(
            Hex("#3C3C3C"), Hex("#A6A6A6"), Hex("#DCDCDC"), Hex("#DCDCDC"),
            Hex("#0E548A"), Hex("#141414"), Hex("#0E548A")),
        ProjectContent = new OrigamiProjectContentStyle(
            Hex("#323232"), Hex("#282828"), Hex("#3C3C3C"),
            Color.FromArgb(15, 255, 255, 255), Color.FromArgb(24, 255, 255, 255),
            Color.FromArgb(220, 14, 84, 138), Hex("#BDBDBD"), Hex("#FFFFFF"),
            Hex("#7DA0FF"), Color.FromArgb(24, 14, 84, 138), Hex("#A6A6A6")),
        Hierarchy = new OrigamiHierarchyStyle(
            Hex("#323232"), Hex("#282828"), Hex("#232323"), Hex("#323232"),
            Hex("#141414"), Color.FromArgb(15, 255, 255, 255), Hex("#7DA0FF"),
            Hex("#FFBFBF")),
        SceneView = new OrigamiSceneViewStyle(
            Hex("#323232"), Hex("#505050"), Hex("#646464"), Hex("#0E548A"),
            Hex("#2C70A8"), Color.FromArgb(90, 255, 255, 255), 20f, 6f, 3f),
        GameView = new OrigamiGameViewStyle(
            Hex("#323232"), Hex("#505050"), Hex("#646464"), 23f, 18f),
        Console = new OrigamiConsoleStyle(
            Hex("#323232"), Color.FromArgb(15, 255, 255, 255), Hex("#505050"), Hex("#141414"),
            Hex("#282828"), Hex("#323232"), Hex("#0E548A"), Hex("#D2D2D2"), Hex("#FFFFFF"),
            Hex("#505050"), Hex("#282828"), Hex("#D2D2D2"), Hex("#7DA0FF"), Hex("#A6A6A6"),
            Hex("#141414"), Hex("#0E548A"), 23f, 18f, 1f, 1f, 11f, 12f, 12f, 20f, 3f,
            16f, 32f, 4f, 8f, 24f, 40f, 5f, 16f, 10f, 6f, 5f, 2f, 14f, 4f, 60f, 60f,
            54f, 16f, 420f, 60f, 300f, 10f, 115),
        AnimationChrome = new OrigamiAnimationChromeStyle(
            Hex("#323232"), Hex("#282828"), Hex("#323232"), Hex("#282828"),
            Hex("#0E548A"), Hex("#9E2A2B"), Hex("#323232"), Hex("#141414"),
            Hex("#C4C4C4"), Color.Black, Hex("#282828"), Hex("#141414"),
            Hex("#0E548A"), Hex("#D2D2D2"), Hex("#DCDCDC"), Hex("#A6A6A6"),
            23f, 18f, 16f, 64f, 18f, 190f, 140f, 12f, 11f),
        AssetInspector = new OrigamiAssetInspectorStyle(
            Hex("#3E3E3E"), Hex("#474747"), Hex("#DCDCDC"), Hex("#3C3C3C"),
            Hex("#232323"), Hex("#505050"), Hex("#282828"), Hex("#A6A6A6"),
            22f, 4f, 8f, 6f, 2f, 3f, 1f, 40f),
        SettingsChrome = new OrigamiSettingsChromeStyle(
            Hex("#323232"), Hex("#282828"), Hex("#323232"), Hex("#323232"),
            Hex("#323232"), Hex("#0E548A"), Color.FromArgb(15, 255, 255, 255),
            Hex("#141414"), Hex("#232323"), Hex("#505050"), Hex("#D2D2D2"),
            Hex("#A6A6A6"), Hex("#282828"), Hex("#A6A6A6"),
            34f, 172f, 8f, 28f, 24f, 700f),
        BorderSoft = Hex("#141414"),
        BorderStrong = Hex("#0F0F0F"),
        Shadow = Color.FromArgb(48, 0, 0, 0),
        Hover = Color.FromArgb(15, 255, 255, 255),
        Selected = Hex("#0E548A"),
        RowAlt = Hex("#323232"),
        RowEven = Hex("#282828"),
    };

    /// <summary>Unity 7.0 Beta (7000.0.0b1) DefaultCommonLight USS palette.</summary>
    public static OrigamiTheme CreateUnity7Light() => new()
    {
        Neutral = Ramp("#B4B4B4", "#F5F5F5", "#CBCBCB", "#D7D7D7", "#E1E1E1", "#F5F5F5", "#FFFFFF"),
        Primary = Ramp("#2B6A9C", "#3A7FB4", "#438CC4", "#6AAAD8", "#A4CEEB", "#B8DAF0", "#CCE6F6"),
        Blue = Ramp("#1E3A7A", "#2A4FA0", "#3C28D2", "#438CC4", "#2E75B6", "#5588DD", "#7DA0FF"),
        Red = Ramp("#5A0000", "#7F0000", "#A61C1C", "#C62828", "#D32222", "#E55353", "#F09090"),
        Green = Ramp("#1B4D2E", "#22663B", "#2B804A", "#349A59", "#3CB371", "#66C78F", "#90DBA9"),
        Amber = Ramp("#333308", "#5C4D08", "#8A6D06", "#B38A04", "#D99F00", "#F4BC02", "#FCD040"),
        Ink = Ramp("#999999", "#737373", "#555555", "#282828", "#090909", "#000000", "#000000"),

        Glass = Hex("#CBCBCB"),
        Field = Hex("#F5F5F5"),
        Popover = Hex("#F2F2F2"),
        TabStrip = Hex("#EBEBEB"),
        TabActive = Hex("#D7D7D7"),
        DockTabs = new OrigamiDockTabStyle(
            Hex("#C8C8C8"), Hex("#737373"), Hex("#090909"), Hex("#282828"),
            Hex("#438CC4"), Hex("#B4B4B4"), Hex("#438CC4")),
        ProjectContent = new OrigamiProjectContentStyle(
            Hex("#D7D7D7"), Hex("#C8C8C8"), Hex("#B4B4B4"),
            Color.FromArgb(15, 0, 0, 0), Color.FromArgb(24, 0, 0, 0),
            Color.FromArgb(220, 67, 140, 196), Hex("#090909"), Hex("#090909"),
            Hex("#3C28D2"), Color.FromArgb(24, 67, 140, 196), Hex("#555555")),
        Hierarchy = new OrigamiHierarchyStyle(
            Hex("#D7D7D7"), Hex("#C8C8C8"), Hex("#E1E1E1"), Hex("#D7D7D7"),
            Hex("#B4B4B4"), Color.FromArgb(15, 0, 0, 0), Hex("#1D4ED8"),
            Hex("#B91C1C")),
        SceneView = new OrigamiSceneViewStyle(
            Hex("#D7D7D7"), Hex("#F5F5F5"), Hex("#FFFFFF"), Hex("#A4CEEB"),
            Hex("#8EC0E4"), Color.FromArgb(90, 0, 0, 0), 20f, 6f, 3f),
        GameView = new OrigamiGameViewStyle(
            Hex("#D7D7D7"), Hex("#BEBEBE"), Hex("#B4B4B4"), 23f, 18f),
        Console = new OrigamiConsoleStyle(
            Hex("#D7D7D7"), Color.FromArgb(15, 0, 0, 0), Hex("#B4B4B4"), Hex("#B4B4B4"),
            Hex("#C8C8C8"), Hex("#D7D7D7"), Hex("#A4CEEB"), Hex("#090909"), Hex("#090909"),
            Hex("#B4B4B4"), Hex("#E1E1E1"), Hex("#090909"), Hex("#3C28D2"), Hex("#555555"),
            Hex("#B4B4B4"), Hex("#438CC4"), 23f, 18f, 1f, 1f, 11f, 12f, 12f, 20f, 3f,
            16f, 32f, 4f, 8f, 24f, 40f, 5f, 16f, 10f, 6f, 5f, 2f, 14f, 4f, 60f, 60f,
            54f, 16f, 420f, 60f, 300f, 10f, 115),
        AnimationChrome = new OrigamiAnimationChromeStyle(
            Hex("#D7D7D7"), Hex("#C8C8C8"), Hex("#D7D7D7"), Hex("#C8C8C8"),
            Hex("#438CC4"), Hex("#C62828"), Hex("#D7D7D7"), Hex("#B4B4B4"),
            Hex("#555555"), Color.Black, Hex("#C8C8C8"), Hex("#B4B4B4"),
            Hex("#A4CEEB"), Hex("#090909"), Hex("#090909"), Hex("#555555"),
            23f, 18f, 16f, 64f, 18f, 190f, 140f, 12f, 11f),
        AssetInspector = new OrigamiAssetInspectorStyle(
            Hex("#CBCBCB"), Hex("#D6D6D6"), Hex("#090909"), Hex("#E1E1E1"),
            Hex("#C8C8C8"), Hex("#B4B4B4"), Hex("#E1E1E1"), Hex("#555555"),
            22f, 4f, 8f, 6f, 2f, 3f, 1f, 40f),
        SettingsChrome = new OrigamiSettingsChromeStyle(
            Hex("#D7D7D7"), Hex("#C8C8C8"), Hex("#D7D7D7"), Hex("#D7D7D7"),
            Hex("#D7D7D7"), Hex("#A4CEEB"), Color.FromArgb(15, 0, 0, 0),
            Hex("#B4B4B4"), Hex("#F5F5F5"), Hex("#B4B4B4"), Hex("#090909"),
            Hex("#555555"), Hex("#C8C8C8"), Hex("#555555"),
            34f, 172f, 8f, 28f, 24f, 700f),
        BorderSoft = Hex("#B4B4B4"),
        BorderStrong = Hex("#7F7F7F"),
        Shadow = Color.FromArgb(32, 0, 0, 0),
        Hover = Color.FromArgb(15, 0, 0, 0),
        Selected = Hex("#A4CEEB"),
        RowAlt = Hex("#D7D7D7"),
        RowEven = Hex("#C8C8C8"),
    };

    private static Color Hex(string s) => ColorTranslator.FromHtml(s);

    private static OrigamiRamp Ramp(string c1, string c2, string c3, string c4, string c5, string c6, string c7) => new()
    {
        C100 = Hex(c1),
        C200 = Hex(c2),
        C300 = Hex(c3),
        C400 = Hex(c4),
        C500 = Hex(c5),
        C600 = Hex(c6),
        C700 = Hex(c7),
    };
}
