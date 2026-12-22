using System;
using System.Collections.Generic;
using System.Drawing;

using XEngine.OrigamiUI;
using XEngine.Scribe;

namespace XEngine.Editor.Theming;

/// <summary>
/// The editor's visual tokens. Aligned to Unity 7.0 Beta (7000.0.0b1) DefaultCommonDark /
/// DefaultCommonLight USS palettes plus the editor's fonts and metrics.
/// </summary>
public static class EditorTheme
{
    /// <summary>Active Unity 7.0 Beta theme polarity (Dark by default, Light opt-in via Preferences).</summary>
    public static EditorThemeMode Mode { get; set; } = EditorThemeMode.Dark;

    public static bool IsLight => Mode == EditorThemeMode.Light;

    // Unity 7.0 Beta dark flags popup list (--unity-colors-context_menu-background #191919).
    internal static readonly OrigamiPopupListStyle UnityFlagsPopupList = new(
        new OrigamiMenuStyle(20f, 12f, 0f, 0f,
            Color.FromArgb(25, 25, 25), Color.FromArgb(80, 80, 80),
            Color.FromArgb(210, 210, 210), Color.FromArgb(122, 122, 122),
            Color.FromArgb(14, 84, 138), Color.FromArgb(255, 255, 255)),
        0f, 0f, 1f, 3f, 3f, 7f, 12f, 8f, 16f, 0f);

    // Unity 7.0 Beta dark inspector enum dropdown matching context_menu-background #191919.
    internal const float UnityInspectorPopupWidth = 143f;
    internal static readonly OrigamiPopupListStyle UnityInspectorPopupList = new(
        new OrigamiMenuStyle(20f, 12f, UnityInspectorPopupWidth, 4f,
            Color.FromArgb(25, 25, 25), Color.FromArgb(80, 80, 80),
            Color.FromArgb(210, 210, 210), Color.FromArgb(122, 122, 122),
            Color.FromArgb(14, 84, 138), Color.FromArgb(255, 255, 255)),
        3f, 3f, 1f, 8f, 8f, 8f, 16f, 12f, 16f, 4f);

    /// <summary>Default transition (seconds) when applying the editor theme to Origami. 0 = snap.</summary>
    public const float OrigamiTransitionSeconds = 0.25f;

    // -- Editor's Origami theme state ----------------------------------
    //
    // The editor owns its own OrigamiTheme and pushes it onto Origami's stack each frame
    // (see PushOrigami). Origami.Root is left untouched. SyncOrigami starts a transition into a
    // freshly-built target theme; TickOrigami advances the lerp once per frame.

    private static OrigamiTheme? _origamiTheme;

    /// <summary>Live theme the editor pushes onto Origami's stack. Frame-fresh when transitioning.</summary>
    public static OrigamiTheme OrigamiTheme
    {
        get
        {
            if (_origamiTheme == null || _origamiTheme.Font == null)
                _origamiTheme = BuildOrigamiTheme();
            return _origamiTheme;
        }
        private set => _origamiTheme = value;
    }

    private static OrigamiTheme? _origamiStart;
    private static OrigamiTheme? _origamiTarget;
    private static float _origamiDuration;
    private static float _origamiElapsed;

    /// <summary>True while a <see cref="SyncOrigami"/> transition is in progress.</summary>
    public static bool IsOrigamiTransitioning => _origamiTarget != null;

    /// <summary>Rebuild the pushed Origami theme and transition toward it.</summary>
    public static void SyncOrigami(float transitionSeconds = OrigamiTransitionSeconds)
    {
        var target = BuildOrigamiTheme();
        if (transitionSeconds <= 0f)
        {
            OrigamiTheme = target;
            _origamiStart = null;
            _origamiTarget = null;
            _origamiDuration = 0f;
            _origamiElapsed = 0f;
            return;
        }

        _origamiStart = OrigamiTheme.Clone();
        _origamiTarget = target;
        _origamiDuration = transitionSeconds;
        _origamiElapsed = 0f;
    }

    /// <summary>Advance the editor's Origami theme transition. Called from the editor's frame loop.</summary>
    public static void TickOrigami(float deltaSeconds)
    {
        if (_origamiTarget == null || _origamiStart == null) return;

        _origamiElapsed += deltaSeconds;
        float t = _origamiDuration > 0f ? Math.Clamp(_origamiElapsed / _origamiDuration, 0f, 1f) : 1f;

        if (t >= 1f)
        {
            OrigamiTheme = _origamiTarget;
            _origamiStart = null;
            _origamiTarget = null;
            _origamiDuration = 0f;
            _origamiElapsed = 0f;
            return;
        }

        OrigamiTheme = XEngine.OrigamiUI.OrigamiTheme.Lerp(_origamiStart, _origamiTarget, t);
    }

    /// <summary>
    /// Push the editor's Origami theme onto Origami's stack. Wrap the editor's render in
    /// <c>using (EditorTheme.PushOrigami()) { ... }</c>.
    /// </summary>
    public static IDisposable PushOrigami() => Origami.PushTheme(OrigamiTheme);

    /// <summary>
    /// The editor theme = the Unity 7.0 Beta Dark/Light palette + the editor's fonts and metrics.
    /// </summary>
    public static OrigamiTheme BuildOrigamiTheme()
    {
        bool light = IsLight;
        var t = light ? OrigamiTheme.CreateUnity7Light() : OrigamiTheme.CreateUnity7Dark();

        // Unity 7.0 Beta collection selection (inactive #3C3C3C dark / #B4B4B4 light).
        t.SelectionStyle = light
            ? new OrigamiSelectionStyle(Color.FromArgb(180, 180, 180), Color.FromArgb(9, 9, 9), Color.FromArgb(40, 40, 40))
            : new OrigamiSelectionStyle(Color.FromArgb(60, 60, 60), Color.White, Color.FromArgb(210, 210, 210));
        t.DragFeedback = true;

        // Compact square property checkboxes (input_field-background #232323 / focus #68AEE2).
        t.Checkboxes = light
            ? new OrigamiCheckboxStyle(14f, 18f, 2f,
                Color.FromArgb(245, 245, 245), Color.FromArgb(255, 255, 255), Color.FromArgb(245, 245, 245),
                Color.FromArgb(180, 180, 180), Color.FromArgb(120, 120, 120), Color.FromArgb(67, 140, 196),
                Color.FromArgb(9, 9, 9), Color.FromArgb(150, 150, 150))
            : new OrigamiCheckboxStyle(14f, 18f, 2f,
                Color.FromArgb(35, 35, 35), Color.FromArgb(42, 42, 42), Color.FromArgb(35, 35, 35),
                Color.FromArgb(20, 20, 20), Color.FromArgb(80, 80, 80), Color.FromArgb(104, 174, 226),
                Color.FromArgb(220, 220, 220), Color.FromArgb(112, 112, 112));
        t.CheckboxIcons = EditorCheckboxIcons.Instance;
        t.FoldoutIcons = EditorFoldoutIcons.Instance;
        // Unity 7.0 Beta segmented tabs (button #505050, hover #646464, selected #0E548A, focus #68AEE2).
        t.SegmentedTabs = light
            ? new OrigamiSegmentedTabStyle(24f, 12f, 6f, 4f,
                Color.FromArgb(245, 245, 245), Color.FromArgb(255, 255, 255), Color.FromArgb(225, 225, 225),
                Color.FromArgb(164, 206, 235), Color.FromArgb(180, 180, 180), Color.FromArgb(67, 140, 196),
                Color.FromArgb(40, 40, 40), Color.FromArgb(115, 115, 115),
                SelectedHoverBackground: Color.FromArgb(142, 192, 228),
                FocusBottomColor: Color.FromArgb(67, 140, 196), FocusBottomHeight: 2f)
            : new OrigamiSegmentedTabStyle(24f, 12f, 6f, 4f,
                Color.FromArgb(80, 80, 80), Color.FromArgb(100, 100, 100), Color.FromArgb(60, 60, 60),
                Color.FromArgb(14, 84, 138), Color.FromArgb(20, 20, 20), Color.FromArgb(104, 174, 226),
                Color.FromArgb(220, 220, 220), Color.FromArgb(140, 140, 140),
                SelectedHoverBackground: Color.FromArgb(44, 112, 168),
                FocusBottomColor: Color.FromArgb(104, 174, 226), FocusBottomHeight: 2f);

        // Unity 7.0 Beta dropdown fields (dropdown-background #505050, hover #646464, focus #68AEE2).
        t.PopupFields = light
            ? new OrigamiPopupFieldStyle(4f, 4f, 4f, 12f, .5f,
                Color.FromArgb(245, 245, 245), Color.FromArgb(255, 255, 255), Color.FromArgb(225, 225, 225),
                Color.FromArgb(180, 180, 180), Color.FromArgb(120, 120, 120), Color.FromArgb(67, 140, 196),
                Color.FromArgb(9, 9, 9), Color.FromArgb(115, 115, 115))
            : new OrigamiPopupFieldStyle(4f, 4f, 4f, 12f, .5f,
                Color.FromArgb(80, 80, 80), Color.FromArgb(100, 100, 100), Color.FromArgb(60, 60, 60),
                Color.FromArgb(20, 20, 20), Color.FromArgb(80, 80, 80), Color.FromArgb(104, 174, 226),
                Color.FromArgb(220, 220, 220), Color.FromArgb(166, 166, 166));
        t.PopupIcons = EditorPopupIcons.Instance;

        // Unity 7.0 Beta dark context/dropdown menus (--unity-colors-context_menu-background #191919).
        t.Menus = light
            ? new OrigamiMenuStyle(22f, 12f, 160f, 4f,
                Color.FromArgb(242, 242, 242), Color.FromArgb(180, 180, 180),
                Color.FromArgb(9, 9, 9), Color.FromArgb(115, 115, 115),
                Color.FromArgb(164, 206, 235), Color.FromArgb(9, 9, 9))
            : new OrigamiMenuStyle(22f, 12f, 160f, 4f,
                Color.FromArgb(25, 25, 25), Color.FromArgb(80, 80, 80),
                Color.FromArgb(210, 210, 210), Color.FromArgb(122, 122, 122),
                Color.FromArgb(14, 84, 138), Color.FromArgb(255, 255, 255));

        t.PopupLists = new OrigamiPopupListStyle(t.Menus.Value,
            3f, 3f, 1f, 8f, 8f, 8f, 22f, 12f, 16f, 4f);

        t.Metrics = new OrigamiMetrics
        {
            // Unity 7.0 Beta property fields: 18px line, 2px gap, 12px text, 4px rounding.
            Fields            = new OrigamiFieldMetrics(18f, 12f, 4f, 4f, 2f, 0f),
            EditorNumericScrub = true,
            Rounding          = Roundness,
            ContainerRounding = Roundness,
            SmallRounding     = MathF.Max(2f, Roundness * 0.5f),
            RowHeight         = RowHeight,
            HeaderHeight      = RowHeight,
            CompactHeight     = RowHeight - 2f,
            FontSize          = FontSize,
            FontSizeSmall     = FontSizeSmall,
            LabelWidth        = LabelWidth,
            SpacingSmall      = Spacing * 0.5f,
            Spacing           = Spacing,
            SpacingMedium     = Spacing * 1.5f,
            SpacingLarge      = Spacing * 2f,
            PaddingSmall      = Padding * (2f / 3f),
            Padding           = Padding,
            PaddingLarge      = Padding * 2f,
            TabBarHeight      = TabBarHeight,
            TabPadding        = TabPadding,
            TabGap            = TabGap,
            TabCloseSize      = TabCloseSize,
            SplitterSize      = SplitterSize,
            DockPadding       = DockPadding,
            IndicatorSize     = IndicatorSize,
            IndicatorGap      = IndicatorGap,
            WindowBackdropBlur = 0f,
        };

        t.Font         = Font;
        t.FontMedium   = FontMedium;
        t.FontSemiBold = FontSemiBold;
        t.FontBold     = FontBold;
        t.FontMono     = FontMono;
        t.Icons        = BuildIconSet();
        t.DockTabScroll = light
            ? new OrigamiDockTabScrollStyle(Color.FromArgb(215, 215, 215),
                Color.FromArgb(190, 190, 190), Color.FromArgb(180, 180, 180), 12f,
                EditorDockTabScrollIcons.Instance)
            : new OrigamiDockTabScrollStyle(Color.FromArgb(50, 50, 50),
                Color.FromArgb(80, 80, 80), Color.FromArgb(20, 20, 20), 12f,
                EditorDockTabScrollIcons.Instance);
        return t;
    }

    /// <summary>The editor overrides Origami's built-in SVG icon set with Font Awesome glyphs (from the
    /// editor's <see cref="EditorIcons"/>) via the theme's <c>Icons</c> hook. Origami standalone keeps its
    /// own vector set. Falls back to Origami's defaults until the icon font is loaded.</summary>
    private static OrigamiIcons BuildIconSet()
    {
        // EditorGlyphIcon resolves the font at draw time, so chrome icons never flash blank before the
        // editor font finishes loading.
        XEngine.Editor.GUI.EditorGlyphIcon I(string glyph) => new(glyph, scale: 0.82f);
        return new OrigamiIcons
        {
            ChevronDown = I(EditorIcons.ChevronDown), ChevronRight = I(EditorIcons.ChevronRight),
            ChevronUp = I(EditorIcons.ChevronUp), ChevronLeft = I(EditorIcons.ChevronLeft),
            ArrowLeft = I(EditorIcons.ArrowLeft), ArrowRight = I(EditorIcons.ArrowRight),
            ArrowUp = I(EditorIcons.ArrowUp), ArrowDown = I(EditorIcons.ArrowDown),
            Check = I(EditorIcons.Check), Close = I(EditorIcons.Xmark),
            Info = I(EditorIcons.CircleInfo), Warning = I(EditorIcons.TriangleExclamation),
            Danger = I(EditorIcons.CircleExclamation), Success = I(EditorIcons.CircleCheck),
            CheckboxOff = I(EditorIcons.Square), CheckboxOn = I(EditorIcons.SquareCheck),
            Search = I(EditorIcons.MagnifyingGlass), More = I(EditorIcons.EllipsisVertical),
            Eye = I(EditorIcons.Eye), EyeOff = I(EditorIcons.EyeSlash),
            Plus = I(EditorIcons.Plus), Pencil = I(EditorIcons.Pencil),
            Trash = I(EditorIcons.Trash), Duplicate = I(EditorIcons.Copy),
            Folder = I(EditorIcons.Folder), FolderPlus = I(EditorIcons.FolderPlus),
            File = I(EditorIcons.File), Document = I(EditorIcons.FileLines),
            Drive = I(EditorIcons.HardDrive), Star = I(EditorIcons.Star),
            Clock = I(EditorIcons.Clock), Desktop = I(EditorIcons.Desktop),
            Download = I(EditorIcons.Download), User = I(EditorIcons.User),
        };
    }

    // -- Fonts ---------------------------------------------------------

    /// <summary>Regular (400) weight the editor's primary UI face.</summary>
    public static FontFile? DefaultFont;
    /// <summary>Bold (700) weight.</summary>
    public static FontFile? DefaultBoldFont;
    public static FontFile? FontMedium;
    public static FontFile? FontSemiBold;
    public static FontFile? FontMono;
    /// <summary>Display face for wordmarks / big headings (Space Grotesk).</summary>
    public static FontFile? FontDisplay;
    /// <summary>Logo face for the XENGINE wordmark (Audiowide).</summary>
    public static FontFile? FontLogo;
    /// <summary>Font Awesome solid (filled) glyphs, for drawing an icon directly in the filled style.</summary>
    public static FontFile? FontIconSolid;
    /// <summary>Font Awesome regular (outline) glyphs, for drawing an icon directly in the outline style.</summary>
    public static FontFile? FontIconOutline;

    /// <summary>
    /// Every fallback face registered on the editor's main Paper instance (icon fonts + the CJK /
    /// international chain), in registration order. Offscreen Paper instances — panel screenshots,
    /// for one — start with no fallbacks, so icons and non-Latin text come out blank unless they
    /// re-register these.
    /// </summary>
    public static readonly List<FontFile> FallbackFonts = new();

    public static FontFile? Font => DefaultFont;
    public static FontFile? FontBold => DefaultBoldFont ?? FontSemiBold ?? DefaultFont;

    public static string DefaultFontName = "Inter";
    public static string DefaultBoldFontName = "Inter";

    // DPI Scaling value
    public static float UserScale { get; set; } = 1f;

    // -- Sizing (Unity 7.0 Beta: body 12px, small 11px, radius 4px, toolbar 32px) --
    public static float MenuBarHeight = 22f;
    public static float ToolbarHeight = 32f;
    public static float StatusBarHeight = 20f;
    public static float RowHeight = 18f;
    public static float Spacing = 3f;
    public static float Padding = 4f;
    public static float FontSize = 12f;
    public static float FontSizeSmall = 11f;
    public static float FontSizeLarge = FontSize + 2f;
    public static float FontSizeLogo = 72f;
    public static float LabelWidth = 150f;
    public static float Roundness = 4f;

    // -- Effects (mirrored from EditorThemeData; applied globally) -----
    public static EditorPerformanceProfile PerformanceProfile = EditorPerformanceProfile.Balanced;
    public static BackdropBlurMode BackdropBlurMode = BackdropBlurMode.Off;
    public static bool GlassBlur
    {
        get => BackdropBlurMode != BackdropBlurMode.Off;
        set => BackdropBlurMode = value ? BackdropBlurMode.Always : BackdropBlurMode.Off;
    }
    public static float BlurAmount = 22f;
    public static bool DropShadows = false;
    public static bool AccentGlow = false;
    public static bool AntiAliasing = true;
    public static bool AnimatedBackground = false;
    public static float BackgroundSpeed = 1f;
    public static EditorBackgroundStyle BackgroundStyle = EditorBackgroundStyle.Color;
    public static Color BackgroundColorA = Color.FromArgb(50, 50, 50);
    public static Color BackgroundColorB = Color.FromArgb(50, 50, 50);
    public static bool BgShowGradients = false;
    public static bool BgShowStars = false;
    public static bool BgShowComets = false;
    public static Color BackgroundVoidColor = Color.FromArgb(20, 20, 20);

    /// <summary>True when the (animated or static) nebula should be drawn rather than a gradient/solid.</summary>
    public static bool UsesNebulaBackground => AnimatedBackground || BackgroundStyle == EditorBackgroundStyle.Nebula;

    /// <summary>Backdrop blur is not supported by the editor UI.</summary>
    public static float EffectiveBlur => 0f;

    public static bool IsBackdropBlurActive(bool interactive) => false;

    public static float IndicatorSize = 28f;
    public static float IndicatorGap = 4f;
    public static float SplitterSize = 1f;
    public static float DockPadding = 1f;

    public static float SidePixelPadding = 10f;
    public static float VerticalNavbarSpacing = 4f;

    public static float TabBarHeight = 24f;
    public static float TabPadding = 8f;
    public static float TabCloseSize = 14f;
    public static float TabGap = 0f;

    // ==================================================================
    //  Colour tokens — views over the locked Unity Dark Origami theme.
    //  Neutral100/200/500 are editor-specific depth stops (void / shell / separator).
    // ==================================================================

    private static OrigamiTheme T => OrigamiTheme;

    // -- Neutral: editor depth stack derived from active Unity 7 Dark/Light Origami theme. --
    public static Color Neutral100 => T.TabStrip;                          // void / frame #141414 (Dark) / #EBEBEB (Light)
    public static Color Neutral200 => T.Neutral.C400;                      // panel body #323232 (Dark) / #D7D7D7 (Light)
    public static Color Neutral300 => T.Neutral.C300;                      // titlebars / headers #3E3E3E / #CBCBCB
    public static Color Neutral400 => T.Neutral.C500;                      // raised surface #3C3C3C / #E1E1E1
    public static Color Neutral500 => T.BorderSoft;                        // border / separator #141414 / #B4B4B4
    public static Color Neutral600 => T.Neutral.C600;                      // buttons #505050 / #F5F5F5
    public static Color Neutral700 => T.Neutral.C700;                      // button hover #646464 / #FFFFFF

    // -- Brand ramps (the editor's ★400 slot maps to the ramp's bright C500 stop). --
    public static Color Purple100 => T.Primary.C100;
    public static Color Purple200 => T.Primary.C200;
    public static Color Purple300 => T.Primary.C300;
    public static Color Purple400 => T.Primary.C500;
    public static Color Purple500 => T.Primary.C600;
    public static Color Purple600 => T.Primary.C700;
    public static Color Purple700 => T.Primary.C700;

    public static Color Blue100 => T.Blue.C100;
    public static Color Blue200 => T.Blue.C200;
    public static Color Blue300 => T.Blue.C300;
    public static Color Blue400 => T.Blue.C500;
    public static Color Blue500 => T.Blue.C600;
    public static Color Blue600 => T.Blue.C700;
    public static Color Blue700 => T.Blue.C700;

    public static Color Red100 => T.Red.C100;
    public static Color Red200 => T.Red.C200;
    public static Color Red300 => T.Red.C300;
    public static Color Red400 => T.Red.C500;
    public static Color Red500 => T.Red.C600;
    public static Color Red600 => T.Red.C700;
    public static Color Red700 => T.Red.C700;

    public static Color Green100 => T.Green.C100;
    public static Color Green200 => T.Green.C200;
    public static Color Green300 => T.Green.C300;
    public static Color Green400 => T.Green.C500;
    public static Color Green500 => T.Green.C600;
    public static Color Green600 => T.Green.C700;
    public static Color Green700 => T.Green.C700;

    public static Color Amber100 => T.Amber.C100;
    public static Color Amber200 => T.Amber.C200;
    public static Color Amber300 => T.Amber.C300;
    public static Color Amber400 => T.Amber.C500;
    public static Color Amber500 => T.Amber.C600;
    public static Color Amber600 => T.Amber.C700;
    public static Color Amber700 => T.Amber.C700;

    // -- Ink: borders (100/200 editor-specific) + text hierarchy (300 hint -> 500 primary). --
    public static Color Ink100 => Color.FromArgb(40, 120, 120, 120);
    public static Color Ink200 => Color.FromArgb(72, 150, 150, 150);
    public static Color Ink300 => T.Ink.C300;
    public static Color Ink400 => T.Ink.C400;
    public static Color Ink500 => T.Ink.C500;
    public static Color Ink600 => T.Ink.C600;
    public static Color Ink700 => T.Ink.C700;
    /// <summary>Dim text tier (below <see cref="Ink300"/>), for de-emphasised metadata.</summary>
    public static Color InkDim => T.Ink.C200;
    /// <summary>Faintest text tier, for the most-muted captions / placeholders.</summary>
    public static Color InkFaint => T.Ink.C100;

    // -- Semantic surfaces / states. --
    /// <summary>Toolbar / header fill (#454545).</summary>
    public static Color Glass => T.Glass;
    /// <summary>The shell toolbar band and dock tab strips (near-black #141414, per Unity 6.7).</summary>
    public static Color Toolbar => T.TabStrip;
    /// <summary>Active dock tab fill (#3C3C3C — brightest surface on the tab strip).</summary>
    public static Color TabActive => T.TabActive;
    /// <summary>Text / numeric / dropdown field fill (#282828).</summary>
    public static Color Field => T.Field;
    /// <summary>Menu / dropdown / popover surface (more opaque so it reads over anything).</summary>
    public static Color Popover => T.Popover;
    /// <summary>Soft hairline border / divider.</summary>
    public static Color BorderSoft => T.BorderSoft;
    /// <summary>Stronger border for focused / emphasised edges.</summary>
    public static Color BorderStrong => T.BorderStrong;
    /// <summary>Drop-shadow colour for popovers, dropdowns and modals.</summary>
    public static Color Shadow => T.Shadow;
    /// <summary>The bright accent (buttons, focus, active). Same as <see cref="Purple400"/>.</summary>
    public static Color Accent => T.Primary.C500;
    /// <summary>Brighter accent for hover.</summary>
    public static Color AccentBright => T.Primary.C600;
    /// <summary>Light accent for text / small highlights.</summary>
    public static Color AccentText => T.Primary.C700;

    public static Color Hover => T.Hover;
    public static Color Selected => T.Selected;
    /// <summary>Odd-row zebra stripe used by Hierarchy (and any tree that opts in).</summary>
    public static Color RowAlt => T.RowAlt;
    /// <summary>Even-row zebra stripe used by Hierarchy (and any tree that opts in).</summary>
    public static Color RowEven => T.RowEven;
    /// <summary>Pressed tool / overlay chrome. Unity Dark lifts the button gray; selection blue is for lists.</summary>
    public static Color ToolbarActive => Neutral600;

    /// <summary>Unity 7 SceneView toolbar chrome tokens.</summary>
    public static OrigamiSceneViewStyle SceneViewChrome => T.SceneView ?? new OrigamiSceneViewStyle(
        Color.FromArgb(60, 60, 60), Color.FromArgb(88, 88, 88), Color.FromArgb(103, 103, 103),
        Color.FromArgb(70, 96, 124), Color.FromArgb(85, 116, 150), Color.FromArgb(110, 255, 255, 255),
        20f, 6f, 3f);

    /// <summary>Unity 7 GameView toolbar chrome tokens.</summary>
    public static OrigamiGameViewStyle GameViewChrome => T.GameView ?? new OrigamiGameViewStyle(
        Color.FromArgb(56, 56, 56), Color.FromArgb(70, 70, 70), Color.FromArgb(80, 80, 80),
        21f, 20f);

    /// <summary>Unity 7 Console toolbar, log list and detail pane tokens.</summary>
    public static OrigamiConsoleStyle ConsoleChrome => T.Console ?? new OrigamiConsoleStyle(
        Color.FromArgb(56, 56, 56), Color.FromArgb(28, 255, 255, 255), Color.FromArgb(69, 69, 69),
        Color.FromArgb(25, 25, 25), Color.FromArgb(42, 42, 42), Color.FromArgb(63, 63, 63),
        Color.FromArgb(44, 93, 135), Color.FromArgb(210, 210, 210), Color.White,
        Color.FromArgb(95, 95, 95), Color.FromArgb(45, 45, 45), Color.FromArgb(210, 210, 210),
        Color.FromArgb(64, 160, 255), Color.FromArgb(166, 166, 166), Color.FromArgb(25, 25, 25),
        Color.FromArgb(44, 93, 135), 21f, 20f, 1f, 1f, 11f, 12f, 12f, 20f, 3f,
        16f, 32f, 4f, 8f, 24f, 40f, 5f, 16f, 10f, 6f, 5f, 2f, 14f, 4f, 60f, 60f,
        54f, 16f, 420f, 60f, 300f, 10f, 115);

    /// <summary>Unity 7 Animation, Animator, Timeline and model-preview chrome tokens.</summary>
    public static OrigamiAnimationChromeStyle AnimationChrome => T.AnimationChrome ?? new OrigamiAnimationChromeStyle(
        Color.FromArgb(56, 56, 56), Color.FromArgb(42, 42, 42), Color.FromArgb(48, 48, 48),
        Color.FromArgb(60, 60, 60), Color.FromArgb(69, 108, 128), Color.FromArgb(128, 64, 64),
        Color.FromArgb(60, 60, 60), Color.FromArgb(35, 35, 35), Color.FromArgb(196, 196, 196),
        Color.Black, Color.FromArgb(49, 49, 49), Color.FromArgb(26, 26, 26),
        Color.FromArgb(44, 93, 135), Color.FromArgb(200, 200, 200), Color.FromArgb(224, 224, 224),
        Color.FromArgb(150, 150, 150), 22f, 18f, 16f, 64f, 18f, 190f, 140f, 12f, 11f);

    /// <summary>Unity 7 asset Inspector section, preview and empty-state chrome tokens.</summary>
    public static OrigamiAssetInspectorStyle AssetInspectorChrome => T.AssetInspector ?? new OrigamiAssetInspectorStyle(
        Color.FromArgb(54, 54, 54), Color.FromArgb(74, 74, 74), Color.FromArgb(200, 200, 200),
        Color.FromArgb(65, 65, 65), Color.FromArgb(32, 32, 32), Color.FromArgb(75, 75, 75),
        Color.FromArgb(42, 42, 42), Color.FromArgb(144, 144, 144),
        20f, 3f, 8f, 6f, 2f, 3f, 1f, 40f);

    /// <summary>Unity 7 Project Settings and Package Manager window chrome tokens.</summary>
    public static OrigamiSettingsChromeStyle SettingsChrome => T.SettingsChrome ?? new OrigamiSettingsChromeStyle(
        Color.FromArgb(56, 56, 56), Color.FromArgb(42, 42, 42), Color.FromArgb(48, 48, 48),
        Color.FromArgb(56, 56, 56), Color.FromArgb(56, 56, 56), Color.FromArgb(44, 93, 135),
        Color.FromArgb(28, 255, 255, 255), Color.FromArgb(25, 25, 25),
        Color.FromArgb(40, 40, 40), Color.FromArgb(90, 90, 90), Color.FromArgb(212, 212, 212),
        Color.FromArgb(166, 166, 166), Color.FromArgb(42, 42, 42), Color.FromArgb(166, 166, 166),
        34f, 172f, 8f, 28f, 24f, 700f);

    /// <summary>Unity 7.0 Beta unified menu bar: dark #141414 in Dark mode, light #EBEBEB in Light mode.</summary>
    public static Color MenuBar => IsLight ? Color.FromArgb(255, 235, 235, 235) : Color.FromArgb(255, 20, 20, 20);
    public static Color MenuBarInk => IsLight ? Color.FromArgb(255, 9, 9, 9) : Color.FromArgb(255, 210, 210, 210);
    public static Color MenuBarInkMuted => IsLight ? Color.FromArgb(255, 85, 85, 85) : Color.FromArgb(255, 166, 166, 166);
    public static Color MenuBarHover => IsLight ? Color.FromArgb(255, 214, 214, 214) : Color.FromArgb(255, 60, 60, 60);

    public static Color WithAlpha(Color c, int a) => Color.FromArgb(a, c.R, c.G, c.B);
}
