using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

using XEngine.OrigamiUI;
using XEngine.Editor.GUI;
using static XEngine.Editor.GUI.EditorGUI;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;

using Color = System.Drawing.Color;
using XEngine.Editor.Thumbnails;
using XEngine.Editor.Projects;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;

namespace XEngine.Editor.GUI.Panels;

public class PreferencesPanel : DockPanel, IScriptReloadCleanup
{
    private const float InitialSidebarWidth = 150f;
    private const float MinSidebarWidth = 100f;
    private const float MaxSidebarWidth = 400f;
    private const float MinContentWidth = 140f;
    private const float SplitterSize = 4f;
    private const float CompactBreakpoint = 560f;

    [MenuItem("Window/General/Preferences", priority: 7)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(PreferencesPanel));

    public override string Title => Loc.Get("panel.preferences");
    public override string Icon => EditorIcons.Sliders;
    public override XEngine.Vector.Float2 MinimumSize => new(640f, 420f);

    internal string SelectedTabId => TabId(_tab);
    internal string SearchText => _search;
    internal static bool IsCompactWidth(float width) => width < CompactBreakpoint;

    private enum Tab { General, Colors, Hierarchy, ExternalTools, GiCache, Diagnostics, Shortcuts }
    private Tab _tab = Tab.General;
    private float _sidebarWidth = InitialSidebarWidth;
    private string _search = "";
    private string? _rebindingId;

    // ── Incremental paint (Program.SettingsPaintIncremental) ─────────────────────────────
    private UiPaperSubtreeRegion? _contentPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(4 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(8 * 1024 * 1024);

    public void OnScriptReloadCleanup()
    {
        _contentPaintRegion?.Dispose();
        _contentPaintRegion = null;
        _paintRegionPaper = null;
    }

    public override void OnClosed() => OnScriptReloadCleanup();

    private void AttachPaintRegion(Paper paper)
    {
        if (!Program.SettingsPaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            _contentPaintRegion?.Dispose();
            _contentPaintRegion = null;
            _paintRegionPaper = paper;
        }
        if (_contentPaintRegion == null)
        {
            paper.StabilizeFontAtlasBeforeRender = true;
            paper.Canvas.EnableFontAtlasRetirement();
            _contentPaintRegion = new UiPaperSubtreeRegion(paper, _paintGeometryBudget, _paintAtlasBudget, 512,
                shareHostFonts: true, compareVisualState: true);
        }
        _contentPaintRegion.Attach(paper.CurrentParent);
    }

    // Theme-driven spacing (between elements) / padding (internal).
    private static float SP => EditorTheme.Spacing;

    // Unity 7 Beta Preferences sidebar categories (zero-alloc static metadata).
    private static readonly (string id, string labelKey, string fallbackLabel, string icon)[] Cats =
    [
        ("general",     "pref.general",     "General",         EditorIcons.Gear),
        ("colors",      "pref.colors",      "Colors",          EditorIcons.Palette),
        ("hierarchy",   "pref.hierarchy",   "Hierarchy",       EditorIconBindings.PanelHierarchy),
        ("external",    "pref.external",    "External Tools",  EditorIcons.Code),
        ("gi",          "pref.gi_cache",    "GI Cache",        EditorIcons.Sun),
        ("diagnostics", "pref.diagnostics", "Diagnostics",     EditorIcons.GaugeHigh),
        ("shortcuts",   "pref.shortcuts",   "Shortcuts",       EditorIcons.Keyboard),
    ];

    // Static option tables — zero per-frame array allocations.
    private static readonly string[] s_scaleLabels = ["100%", "110%", "125%", "150%"];
    private static readonly float[] s_scaleValues = [1f, 1.1f, 1.25f, 1.5f];
    internal static readonly string[] ThemeLabels = ["XEngine Dark", "XEngine Light"];
    private static readonly string[] s_fontModeLabels = ["Pixel-Grid (Crisp <= 28px)", "Signed Distance Field (SDF)"];
    private static readonly string[] s_thumbOptions = ["32", "64", "128"];
    private static readonly string[] s_backendValues = OperatingSystem.IsWindows()
        ? ["auto", "metal", "opengl", "vulkan", "d3d12", "d3d11", "null", "webgpu"]
        : ["auto", "metal", "opengl", "vulkan", "d3d12", "d3d11", "null"];
    private static readonly string[] s_editorValues =
    [
        ExternalCodeEditor.Auto, ExternalCodeEditor.SystemDefault, ExternalCodeEditor.VsCode,
        ExternalCodeEditor.Rider, ExternalCodeEditor.VisualStudio, ExternalCodeEditor.Custom
    ];
    private static readonly KeyCode[] s_allKeyCodes = Enum.GetValues<KeyCode>();

    // Static search alias tables (zero-alloc loop matching).
    private static readonly string[] s_generalKeys =
    [
        "pref.language", "pref.ui_scale", "pref.projects_path", "pref.auto_save",
        "pref.reimport_focus", "pref.on_demand_rendering", "pref.thumbnail_size",
        "pref.graphics_backend",
        "pref.code_editor", "pref.code_editor_path", "pref.code_editor_args",
        "pref.maintenance", "pref.clear_cache"
    ];
    private static readonly string[] s_generalTerms =
    [
        "language", "lang", "scale", "interface scale", "theme", "dark", "light",
        "font", "pixel grid", "sdf", "project path", "autosave",
        "save", "reimport", "focus", "on demand", "rendering", "thumbnail",
        "backend", "graphics", "external editor", "path",
        "arguments", "args", "maintenance", "cache",
        "100%", "110%", "125%", "150%", "32", "64", "128",
        "Metal", "OpenGL", "Vulkan", "Direct3D12", "Direct3D11", "d3d11", "WebGPU", "Null (headless)",
        "Visual Studio Code", "Rider", "Visual Studio"
    ];
    private static readonly string[] s_hierarchyKeys =
    [
        "pref.hierarchy", "pref.hierarchy_window", "pref.hierarchy_icons",
        "pref.hierarchy_icons.components_and_gizmos", "pref.hierarchy_icons.components_only",
        "pref.hierarchy_icons.game_object_only", "pref.hierarchy_activation_toggle",
        "pref.hierarchy_lines", "pref.hierarchy_minimal_mode"
    ];
    private static readonly string[] s_hierarchyTerms =
    [
        "hierarchy", "icons", "activation", "toggle", "checkbox", "hover",
        "active", "enabled", "lines", "minimal", "multi-select",
        "层级", "勾选框", "启用", "连接线", "精简"
    ];
    private static readonly string[] s_colorTerms =
    [
        "colors", "palette", "theme", "dark", "light", "accent", "selection",
        "xengine", "chrome", "surface", "swatch"
    ];
    private static readonly string[] s_externalTerms =
    [
        "external", "tools", "code editor", "script editor", "vscode", "visual studio",
        "rider", "path", "arguments", "args", "graphics", "backend",
        "vulkan", "direct3d12", "d3d12", "direct3d11", "d3d11", "opengl", "metal", "webgpu"
    ];
    private static readonly string[] s_giTerms =
    [
        "gi", "cache", "global illumination", "lightmap", "surface cache",
        "clear cache", "maintenance", "bake"
    ];
    private static readonly string[] s_diagnosticsTerms =
    [
        "diagnostics", "performance", "fps", "status bar", "on demand", "rendering",
        "incremental", "subtree", "budget", "asset work", "pixel grid", "font",
        "crash", "bug", "report", "sentry", "glitchtip", "dsn", "log", "redact"
    ];

    // Per-instance reusable scratch lists (eliminates per-frame LINQ allocations).
    private readonly List<ShortcutDefinition> _shortcutBuffer = new();
    private readonly List<(string id, string label, string icon)> _visibleCatList = new(7);
    private readonly List<string> _visibleCatIds = new(7);
    private readonly List<string> _matchingCatIds = new(7);
    private (string id, string label, string icon)[] _visibleCatArray = Array.Empty<(string, string, string)>();
    private string[] _compactLabelArray = Array.Empty<string>();
    private string? _cachedLocale;
    private readonly string[] _hierarchyIconModes = new string[3];
    private readonly string[] _backendOptions = new string[s_backendValues.Length];
    private readonly string[] _editorOptions = new string[6];

    private void EnsureLocalizedOptions()
    {
        string locale = Loc.CurrentLocale;
        if (string.Equals(_cachedLocale, locale, StringComparison.Ordinal)) return;
        _cachedLocale = locale;
        _hierarchyIconModes[0] = Loc.Get("pref.hierarchy_icons.components_and_gizmos");
        _hierarchyIconModes[1] = Loc.Get("pref.hierarchy_icons.components_only");
        _hierarchyIconModes[2] = Loc.Get("pref.hierarchy_icons.game_object_only");
        _backendOptions[0] = Loc.Get("pref.auto");
        _backendOptions[1] = "Metal";
        _backendOptions[2] = "OpenGL";
        _backendOptions[3] = "Vulkan";
        _backendOptions[4] = "Direct3D12";
        _backendOptions[5] = "Direct3D11";
        _backendOptions[6] = "Null (headless)";
        if (OperatingSystem.IsWindows()) _backendOptions[7] = "WebGPU (wgpu-native)";
        _editorOptions[0] = Loc.Get("pref.auto");
        _editorOptions[1] = Loc.Get("pref.system_default");
        _editorOptions[2] = "Visual Studio Code";
        _editorOptions[3] = "Rider";
        _editorOptions[4] = "Visual Studio";
        _editorOptions[5] = Loc.Get("pref.custom");
    }

    private static string ResolveCategoryLabel(string labelKey, string fallback)
    {
        string localized = Loc.Get(labelKey);
        return string.IsNullOrEmpty(localized) || string.Equals(localized, labelKey, StringComparison.Ordinal)
            ? fallback
            : localized;
    }

    private static string TabId(Tab t) => t switch
    {
        Tab.Colors => "colors",
        Tab.Hierarchy => "hierarchy",
        Tab.ExternalTools => "external",
        Tab.GiCache => "gi",
        Tab.Diagnostics => "diagnostics",
        Tab.Shortcuts => "shortcuts",
        _ => "general",
    };

    private static Tab ParseTab(string id) => id switch
    {
        "colors" => Tab.Colors,
        "hierarchy" => Tab.Hierarchy,
        "external" => Tab.ExternalTools,
        "gi" => Tab.GiCache,
        "diagnostics" => Tab.Diagnostics,
        "shortcuts" => Tab.Shortcuts,
        _ => Tab.General,
    };

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        EnsureLocalizedOptions();
        var settings = EditorSettings.Instance;
        var metrics = Origami.Current.Metrics;

        string query = _search.Trim();
        _shortcutBuffer.Clear();
        foreach (var sc in ShortcutManager.GetAllShortcuts())
            _shortcutBuffer.Add(sc);

        bool generalMatches = query.Length == 0 || HasGeneralMatch(query, settings);
        bool colorsMatch = query.Length == 0 || HasColorsMatch(query);
        bool hierarchyMatches = query.Length == 0 || HasHierarchyMatch(query);
        bool externalMatches = query.Length == 0 || HasExternalToolsMatch(query, settings);
        bool giMatches = query.Length == 0 || HasGiCacheMatch(query);
        bool diagnosticsMatch = query.Length == 0 || HasDiagnosticsMatch(query);
        bool shortcutsMatch = query.Length == 0 || HasShortcutMatch(query, _shortcutBuffer);
        bool anyMatch = generalMatches || colorsMatch || hierarchyMatches || externalMatches || giMatches || diagnosticsMatch || shortcutsMatch;

        BuildVisibleCategories(query, generalMatches, colorsMatch, hierarchyMatches, externalMatches, giMatches, diagnosticsMatch, shortcutsMatch);
        string activeCategoryId = ResolveVisibleCategory(TabId(_tab), _visibleCatIds, _matchingCatIds);

        using (paper.Column("pref_root").Width(width).Height(height).Clip().Enter())
        {
            using (paper.Row("pref_toolbar").Width(width).Height(EditorToolbar.Height)
                .Padding(metrics.PaddingLarge, metrics.PaddingLarge, 5, 5).RowBetween(8)
                .BackgroundColor(EditorTheme.SettingsChrome.ToolbarBackground).Enter())
            {
                paper.Box("pref_toolbar_title").Width(92).Height(EditorToolbar.Height - 10)
                    .Text($"{EditorIcons.Sliders}  {Title}", font)
                    .TextColor(EditorTheme.SettingsChrome.Text).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
                EditorToolbar.Search(paper, "pref_search", _search, value => _search = value ?? "",
                    Math.Min(300f, Math.Max(0f, width - metrics.PaddingLarge * 2)),
                    Loc.Get("project.search"), height: 18f)
                    .Show();
                paper.Box("pref_toolbar_spacer").Width(UnitValue.StretchOne).IsNotInteractable();
            }

            float mainHeight = Math.Max(0f, height - EditorToolbar.Height);
            bool compact = IsCompactWidth(width);
            if (compact)
            {
                using (paper.Column("pref_compact_main").Width(width).Height(mainHeight).Clip().Enter())
                {
                    if (_visibleCatArray.Length > 0)
                    {
                        int activeIndex = 0;
                        for (int i = 0; i < _visibleCatArray.Length; i++)
                        {
                            if (_visibleCatArray[i].id == activeCategoryId) { activeIndex = i; break; }
                        }
                        Origami.Dropdown(paper, "pref_compact_category", activeIndex,
                            index =>
                            {
                                if ((uint)index < (uint)_visibleCatArray.Length)
                                    _tab = ParseTab(_visibleCatArray[index].id);
                            }, _compactLabelArray)
                            .Width(Math.Min(240f, Math.Max(160f, width - metrics.PaddingLarge * 2)))
                            .Height(24f).Show();
                    }
                    DrawContent(paper, font, width, mainHeight - 30f, settings, _shortcutBuffer,
                        query, activeCategoryId, anyMatch);
                }
            }
            else using (paper.Row("pref_main").Width(width).Height(mainHeight).Clip().Enter())
            {
                float side = FitSidebarWidth(_sidebarWidth, width);
                float splitter = Math.Min(SplitterSize, Math.Max(0f, width - side));
                EditorGUI.Sidebar(paper, "pref_side", _visibleCatArray, activeCategoryId,
                    c => _tab = ParseTab(c), width: side);
                paper.Box("pref_vdiv").Width(splitter).BackgroundColor(EditorTheme.BorderSoft)
                    .Cursor(PaperCursor.ResizeHorizontal)
                    .OnDragStart(_ => _sidebarWidth = side)
                    .OnDragging(e => _sidebarWidth = FitSidebarWidth(_sidebarWidth + (float)e.Delta.X, width));

                float contentW = Math.Max(0f, width - side - splitter);
                DrawContent(paper, font, contentW, mainHeight, settings, _shortcutBuffer, query,
                    activeCategoryId, anyMatch);
            }
        }
    }

    private void BuildVisibleCategories(string query, bool generalMatches, bool colorsMatch,
        bool hierarchyMatches, bool externalMatches, bool giMatches, bool diagnosticsMatch, bool shortcutsMatch)
    {
        _visibleCatList.Clear();
        _visibleCatIds.Clear();
        _matchingCatIds.Clear();

        for (int i = 0; i < Cats.Length; i++)
        {
            var c = Cats[i];
            bool hasMatch = c.id switch
            {
                "general" => generalMatches,
                "colors" => colorsMatch,
                "hierarchy" => hierarchyMatches,
                "external" => externalMatches,
                "gi" => giMatches,
                "diagnostics" => diagnosticsMatch,
                _ => shortcutsMatch,
            };
            string label = ResolveCategoryLabel(c.labelKey, c.fallbackLabel);
            if (hasMatch) _matchingCatIds.Add(c.id);
            if (CategoryMatchesPreferenceSearch(query, label, hasMatch))
            {
                _visibleCatList.Add((c.id, label, c.icon));
                _visibleCatIds.Add(c.id);
            }
        }

        if (_visibleCatArray.Length != _visibleCatList.Count)
        {
            _visibleCatArray = new (string, string, string)[_visibleCatList.Count];
            _compactLabelArray = new string[_visibleCatList.Count];
        }
        for (int i = 0; i < _visibleCatList.Count; i++)
        {
            _visibleCatArray[i] = _visibleCatList[i];
            _compactLabelArray[i] = _visibleCatList[i].label;
        }
    }

    private void DrawContent(Paper paper, Scribe.FontFile font, float width, float height,
        EditorSettings settings, IReadOnlyList<ShortcutDefinition> shortcuts, string query,
        string activeCategoryId, bool anyMatch)
    {
        var metrics = Origami.Current.Metrics;
        Origami.ScrollView(paper, "pref_content", width, Math.Max(1f, height)).Body(() =>
        {
            if (!string.IsNullOrWhiteSpace(query) && !anyMatch)
            {
                paper.Box("pref_no_results").Height(EditorTheme.RowHeight)
                    .Margin(metrics.PaddingLarge, 0, metrics.PaddingLarge, 0)
                    .Text(NoSearchResultsLabel, font)
                    .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            }
            else
            {
                using (paper.Column("pref_content_col").Height(UnitValue.Auto).Padding(0, 0, 8, 12).Enter())
                {
                    AttachPaintRegion(paper);
                    switch (ParseTab(activeCategoryId))
                    {
                        case Tab.Colors: DrawColors(paper, font, settings); break;
                        case Tab.Hierarchy: DrawHierarchy(paper, settings); break;
                        case Tab.ExternalTools: DrawExternalTools(paper, settings); break;
                        case Tab.GiCache: DrawGiCache(paper, font); break;
                        case Tab.Diagnostics: DrawDiagnostics(paper, font, settings); break;
                        case Tab.Shortcuts: DrawShortcuts(paper, font, width, shortcuts, query); break;
                        default: DrawGeneral(paper, settings); break;
                    }
                }
            }
        });
    }

    public override bool SerializeState(JsonObject state)
    {
        state["sidebarWidth"] = ClampSidebarWidth(_sidebarWidth);
        state["tab"] = TabId(_tab);
        state["search"] = _search;
        state["rebindingId"] = _rebindingId;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state["sidebarWidth"] is JsonValue value && value.TryGetValue<float>(out float width))
            _sidebarWidth = ClampSidebarWidth(width);
        if (state["tab"] is JsonValue tabValue && tabValue.TryGetValue<string>(out string? tab))
            _tab = ParseTab(tab ?? string.Empty);
        if (state["search"] is JsonValue searchValue && searchValue.TryGetValue<string>(out string? search))
            _search = search ?? string.Empty;
        if (state["rebindingId"] is JsonValue rebindingValue
            && rebindingValue.TryGetValue<string>(out string? rebinding)
            && !string.IsNullOrWhiteSpace(rebinding))
        {
            _rebindingId = rebinding;
            ShortcutManager.IsRebinding = true;
        }
    }

    private static float ClampSidebarWidth(float width)
        => float.IsFinite(width) ? Math.Clamp(width, MinSidebarWidth, MaxSidebarWidth) : InitialSidebarWidth;

    private static float FitSidebarWidth(float preferredWidth, float panelWidth)
    {
        float available = Math.Max(0f, panelWidth - SplitterSize - MinContentWidth);
        float max = Math.Min(MaxSidebarWidth, available);
        float min = Math.Min(MinSidebarWidth, max);
        return Math.Clamp(ClampSidebarWidth(preferredWidth), min, max);
    }

    private static bool ContainsTerm(string term, string? candidate)
        => !string.IsNullOrEmpty(candidate) && candidate.Contains(term, StringComparison.OrdinalIgnoreCase);

    internal static bool HasGeneralMatch(string query, EditorSettings settings)
    {
        string term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return true;

        for (int i = 0; i < s_generalKeys.Length; i++)
        {
            string k = s_generalKeys[i];
            if (ContainsTerm(term, k) || ContainsTerm(term, Loc.Get(k))) return true;
        }
        for (int i = 0; i < s_generalTerms.Length; i++)
        {
            if (ContainsTerm(term, s_generalTerms[i])) return true;
        }

        if (ContainsTerm(term, Loc.Get("pref.auto"))
            || ContainsTerm(term, Loc.Get("pref.system_default"))
            || ContainsTerm(term, Loc.Get("pref.custom")))
            return true;

        string currentEditor = string.IsNullOrWhiteSpace(settings.ExternalCodeEditor)
            ? ExternalCodeEditor.Auto
            : settings.ExternalCodeEditor;
        if (ContainsTerm(term, settings.DefaultProjectsPath)
            || ContainsTerm(term, settings.PreferredGraphicsBackend)
            || ContainsTerm(term, settings.ExternalCodeEditor)
            || ContainsTerm(term, currentEditor))
            return true;

        if (currentEditor == ExternalCodeEditor.Custom
            && (ContainsTerm(term, settings.ExternalCodeEditorCustomPath)
                || ContainsTerm(term, settings.ExternalCodeEditorCustomArgs)))
            return true;

        return false;
    }

    internal static bool HasColorsMatch(string query)
    {
        string term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return true;
        for (int i = 0; i < s_colorTerms.Length; i++)
            if (ContainsTerm(term, s_colorTerms[i])) return true;
        return false;
    }

    internal static bool HasHierarchyMatch(string query)
    {
        string term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return true;
        for (int i = 0; i < s_hierarchyKeys.Length; i++)
        {
            string k = s_hierarchyKeys[i];
            if (ContainsTerm(term, k) || ContainsTerm(term, Loc.Get(k))) return true;
        }
        for (int i = 0; i < s_hierarchyTerms.Length; i++)
            if (ContainsTerm(term, s_hierarchyTerms[i])) return true;
        return false;
    }

    internal static bool HasExternalToolsMatch(string query, EditorSettings settings)
    {
        string term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return true;
        for (int i = 0; i < s_externalTerms.Length; i++)
            if (ContainsTerm(term, s_externalTerms[i])) return true;
        if (ContainsTerm(term, settings.PreferredGraphicsBackend)
            || ContainsTerm(term, settings.ExternalCodeEditor)
            || ContainsTerm(term, settings.ExternalCodeEditorCustomPath)
            || ContainsTerm(term, settings.ExternalCodeEditorCustomArgs))
            return true;
        return false;
    }

    internal static bool HasGiCacheMatch(string query)
    {
        string term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return true;
        for (int i = 0; i < s_giTerms.Length; i++)
            if (ContainsTerm(term, s_giTerms[i])) return true;
        return false;
    }

    internal static bool HasDiagnosticsMatch(string query)
    {
        string term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return true;
        for (int i = 0; i < s_diagnosticsTerms.Length; i++)
            if (ContainsTerm(term, s_diagnosticsTerms[i])) return true;
        return false;
    }

    internal static bool CategoryMatchesPreferenceSearch(string? query, string categoryTitle,
        bool hasMatchingEntries)
        => string.IsNullOrWhiteSpace(query)
            || hasMatchingEntries
            || MatchesPreferenceSearch(query, categoryTitle);

    private static bool HasShortcutMatch(string query, IReadOnlyList<ShortcutDefinition> shortcuts)
    {
        for (int i = 0; i < shortcuts.Count; i++)
        {
            if (ShortcutMatches(query, shortcuts[i])) return true;
        }
        return MatchesPreferenceSearch(query, Loc.Get("pref.reset_all"), "reset all");
    }

    internal static string ResolveVisibleCategory(string selectedCategoryId,
        IReadOnlyList<string> visibleCategoryIds, IReadOnlyList<string> matchingCategoryIds)
    {
        for (int i = 0; i < matchingCategoryIds.Count; i++)
            if (matchingCategoryIds[i] == selectedCategoryId) return selectedCategoryId;

        for (int i = 0; i < matchingCategoryIds.Count; i++)
        {
            string candidate = matchingCategoryIds[i];
            for (int j = 0; j < visibleCategoryIds.Count; j++)
                if (visibleCategoryIds[j] == candidate) return candidate;
        }

        for (int i = 0; i < visibleCategoryIds.Count; i++)
            if (visibleCategoryIds[i] == selectedCategoryId) return selectedCategoryId;

        return visibleCategoryIds.Count > 0 ? visibleCategoryIds[0] : string.Empty;
    }

    internal static bool ShouldShowNoSearchResults(string? query, bool generalMatches,
        bool shortcutsMatch)
        => !string.IsNullOrWhiteSpace(query) && !generalMatches && !shortcutsMatch;

    private static string NoSearchResultsLabel
        => Loc.CurrentLocale.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "没有匹配的设置"
            : "No preferences match your search.";

    internal static bool MatchesPreferenceSearch(string? query, params string?[] candidates)
    {
        string term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return true;
        for (int i = 0; i < candidates.Length; i++)
        {
            if (ContainsTerm(term, candidates[i])) return true;
        }
        return false;
    }

    private bool GeneralEntryMatches(string key, string? a1 = null, string? a2 = null, string? a3 = null)
    {
        string term = _search.Trim();
        if (term.Length == 0) return true;
        return ContainsTerm(term, key)
            || ContainsTerm(term, Loc.Get(key))
            || ContainsTerm(term, a1)
            || ContainsTerm(term, a2)
            || ContainsTerm(term, a3);
    }

    private bool GeneralEntryMatchesList(string key, string? a1, string? a2, string[] list1, string[]? list2 = null)
    {
        if (GeneralEntryMatches(key, a1, a2)) return true;
        string term = _search.Trim();
        for (int i = 0; i < list1.Length; i++)
            if (ContainsTerm(term, list1[i])) return true;
        if (list2 != null)
        {
            for (int i = 0; i < list2.Length; i++)
                if (ContainsTerm(term, list2[i])) return true;
        }
        return false;
    }

    private static bool ShortcutMatches(string query, ShortcutDefinition shortcut)
    {
        string term = query.Trim();
        if (term.Length == 0) return true;
        return ContainsTerm(term, shortcut.DisplayName)
            || ContainsTerm(term, shortcut.Id)
            || ContainsTerm(term, shortcut.Category)
            || ContainsTerm(term, ShortcutManager.GetDisplayString(shortcut.Binding));
    }

    // ================================================================
    //  General (Unity 7 Beta: Theme, Typography, Language, Scale, Save, Hierarchy)
    // ================================================================

    private void DrawGeneral(Paper paper, EditorSettings s)
    {
        int scaleIndex = 0;
        float bestDelta = float.MaxValue;
        for (int i = 0; i < s_scaleValues.Length; i++)
        {
            float d = Math.Abs(s_scaleValues[i] - s.UiScale);
            if (d < bestDelta) { bestDelta = d; scaleIndex = i; }
        }
        int thumbIndex = s.ThumbnailSize switch { 64 => 1, 128 => 2, _ => 0 };
        int themeIndex = s.ThemeMode == EditorThemeMode.Light ? 1 : 0;
        int fontModeIndex = s.PixelGridFontRasterization ? 0 : 1;

        bool showTheme = GeneralEntryMatches("Editor Theme", "theme", "dark", "light");
        bool showFontMode = GeneralEntryMatches("Font Rendering", "font", "pixel grid", "sdf");
        bool showLanguage = GeneralEntryMatches("pref.language", "language", "lang");
        bool showScale = GeneralEntryMatchesList("pref.ui_scale", "scale", "interface scale", s_scaleLabels);
        bool showProjectsPath = GeneralEntryMatches("pref.projects_path", "project path", s.DefaultProjectsPath);
        bool showAutoSave = GeneralEntryMatches("pref.auto_save", "save", "autosave");
        bool showReimport = GeneralEntryMatches("pref.reimport_focus", "reimport", "focus");
        bool showThumbSize = GeneralEntryMatchesList("pref.thumbnail_size", "thumbnail", null, s_thumbOptions);

        bool showGeneralSection = showTheme || showFontMode || showLanguage || showScale || showProjectsPath
            || showAutoSave || showReimport || showThumbSize;
        if (showGeneralSection)
        {
            EditorGUI.SectionHeader(paper, "pref_gen_hdr", Loc.Get("pref.general"), first: true);

            if (showTheme)
                EditorGUI.SettingsRow(paper, "pref_theme_mode", Loc.Get("pref.editor_theme"), () =>
                    Origami.Dropdown(paper, "pref_theme_mode_dd", themeIndex,
                        v =>
                        {
                            s.ThemeMode = v == 1 ? EditorThemeMode.Light : EditorThemeMode.Dark;
                            s.Save();
                            s.ApplyTheme();
                            EditorApplication.Instance?.RequestContinuousRedraw();
                        }, ThemeLabels).Show());

            if (showFontMode)
                EditorGUI.SettingsRow(paper, "pref_font_mode", Loc.Get("pref.font_rasterization"), () =>
                    Origami.Dropdown(paper, "pref_font_mode_dd", fontModeIndex,
                        v =>
                        {
                            s.PixelGridFontRasterization = v == 0;
                            s.Save();
                            EditorApplication.Instance?.RequestContinuousRedraw();
                        }, s_fontModeLabels).Show());

            if (showLanguage)
                EditorGUI.SettingsRow(paper, "pref_lang", Loc.Get("pref.language"), () =>
                    Origami.Dropdown(paper, "pref_lang_dd", LocaleHelper.GetIndex(Loc.CurrentLocale),
                        LocaleHelper.SetLocale, LocaleHelper.Names).Show());

            if (showScale)
                EditorGUI.SettingsRow(paper, "pref_ui_scale", Loc.Get("pref.ui_scale"), () =>
                    Origami.Dropdown(paper, "pref_ui_scale_dd", scaleIndex,
                        v =>
                        {
                            s.UiScale = s_scaleValues[v];
                            s.Save();
                            EditorTheme.UserScale = s.UiScale;
                        }, s_scaleLabels).Show());

            if (showProjectsPath)
                EditorGUI.SettingsRow(paper, "pref_proj_path", Loc.Get("pref.projects_path"), () =>
                    Origami.TextField(paper, "pref_proj_path_v", s.DefaultProjectsPath,
                        v => { s.DefaultProjectsPath = v; s.Save(); }).Show());

            if (showAutoSave)
                EditorGUI.SettingsToggle(paper, "pref_auto_save", Loc.Get("pref.auto_save"), SaveManager.AutoSaveEnabled,
                    v => { SaveManager.AutoSaveEnabled = v; s.AutoSaveLayout = v; s.Save(); });
            if (showReimport)
                EditorGUI.SettingsToggle(paper, "pref_reimport_focus", Loc.Get("pref.reimport_focus"), s.ReimportOnFocusOnly,
                    v => { s.ReimportOnFocusOnly = v; s.Save(); });

            if (showThumbSize)
                EditorGUI.SettingsRow(paper, "pref_thumb_size", Loc.Get("pref.thumbnail_size"), () =>
                    Origami.Dropdown(paper, "pref_thumb_size_v", thumbIndex,
                        v =>
                        {
                            s.ThumbnailSize = v switch { 1 => 64, 2 => 128, _ => 32 };
                            s.Save();
                            ThumbnailGenerator.DeleteAll();
                            EditorAssetBackend.Instance?.ClearThumbnailTextureCache();
                        }, s_thumbOptions).Show());
        }
    }

    // ================================================================
    //  Hierarchy (Icons, Activation Toggle, Lines, Minimal Mode)
    // ================================================================

    private void DrawHierarchy(Paper paper, EditorSettings s)
    {
        EditorGUI.SectionHeader(paper, "pref_hierarchy_window_hdr", Loc.Get("pref.hierarchy_window"), first: true);
        EditorGUI.SettingsRow(paper, "pref_hierarchy_icons", Loc.Get("pref.hierarchy_icons"), () =>
            Origami.Dropdown(paper, "pref_hierarchy_icons_dd", (int)HierarchyGameObjectIconModeState.Current,
                v => HierarchyGameObjectIconModeState.SetPreference(s, (HierarchyGameObjectIconMode)v),
                _hierarchyIconModes).Show());
        EditorGUI.SettingsToggle(paper, "pref_hierarchy_activation_toggle",
            Loc.Get("pref.hierarchy_activation_toggle"), s.HierarchyShowActivationToggle,
            v =>
            {
                s.HierarchyShowActivationToggle = v;
                s.Save();
                EditorApplication.Instance?.RequestContinuousRedraw();
            });
        EditorGUI.SettingsToggle(paper, "pref_hierarchy_lines",
            Loc.Get("pref.hierarchy_lines"), s.HierarchyShowLines,
            v =>
            {
                s.HierarchyShowLines = v;
                s.Save();
                EditorApplication.Instance?.RequestContinuousRedraw();
            });
        EditorGUI.SettingsToggle(paper, "pref_hierarchy_minimal_mode",
            Loc.Get("pref.hierarchy_minimal_mode"), s.HierarchyMinimalMode,
            v =>
            {
                s.HierarchyMinimalMode = v;
                s.Save();
                EditorApplication.Instance?.RequestContinuousRedraw();
            });
    }

    // ================================================================
    //  Colors (Unity 7 Beta Palette Preview & Theme Switch)
    // ================================================================

    private void DrawColors(Paper paper, Scribe.FontFile font, EditorSettings s)
    {
        EditorGUI.SectionHeader(paper, "pref_col_hdr", "Color Palette", first: true);
        int themeIndex = s.ThemeMode == EditorThemeMode.Light ? 1 : 0;
        EditorGUI.SettingsRow(paper, "pref_col_theme", Loc.Get("pref.active_theme"), () =>
            Origami.Dropdown(paper, "pref_col_theme_dd", themeIndex,
                v =>
                {
                    s.ThemeMode = v == 1 ? EditorThemeMode.Light : EditorThemeMode.Dark;
                    s.Save();
                    s.ApplyTheme();
                    EditorApplication.Instance?.RequestContinuousRedraw();
                }, ThemeLabels).Show());

        EditorGUI.SectionHeader(paper, "pref_col_swatches", "Semantic Tokens");
        DrawColorSwatchRow(paper, font, "pref_sw_chrome", "Tab Strip / Chrome Void", EditorTheme.Toolbar);
        DrawColorSwatchRow(paper, font, "pref_sw_body", "Panel Body / Active Tab", EditorTheme.Neutral400);
        DrawColorSwatchRow(paper, font, "pref_sw_alt", "Alternating Row / Secondary", EditorTheme.RowEven);
        DrawColorSwatchRow(paper, font, "pref_sw_field", "Input Field / Track", EditorTheme.Field);
        DrawColorSwatchRow(paper, font, "pref_sw_btn", "Button Surface", EditorTheme.Neutral600);
        DrawColorSwatchRow(paper, font, "pref_sw_sel", "Selection Highlight", EditorTheme.Selected);
        DrawColorSwatchRow(paper, font, "pref_sw_err", "Console Error", EditorTheme.Red400);
        DrawColorSwatchRow(paper, font, "pref_sw_warn", "Console Warning", EditorTheme.Amber400);
        DrawColorSwatchRow(paper, font, "pref_sw_anystate", "Animator Any State", XEngine.Editor.AnimationEditor.AnimationEditorChrome.AnyStateAccent);
        DrawColorSwatchRow(paper, font, "pref_sw_entry", "Animator Entry", XEngine.Editor.AnimationEditor.AnimationEditorChrome.EntryAccent);
        DrawColorSwatchRow(paper, font, "pref_sw_exit", "Animator Exit", XEngine.Editor.AnimationEditor.AnimationEditorChrome.ExitAccent);
    }

    private static void DrawColorSwatchRow(Paper paper, Scribe.FontFile font, string id, string label, Color color)
    {
        EditorGUI.SettingsRow(paper, id, label, () =>
        {
            using (paper.Row(UiId.Cat(id, "_r")).Height(EditorTheme.RowHeight - 4f).RowBetween(8).Enter())
            {
                paper.Box(UiId.Cat(id, "_sw")).Width(56).Height(EditorTheme.RowHeight - 6f)
                    .BackgroundColor(color)
                    .BorderColor(EditorTheme.BorderStrong).BorderWidth(1)
                    .Rounded(EditorTheme.Roundness);
                paper.Box(UiId.Cat(id, "_hex")).Width(72).Height(EditorTheme.RowHeight - 6f)
                    .Text($"#{color.R:X2}{color.G:X2}{color.B:X2}", EditorTheme.FontMono ?? font)
                    .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            }
        });
    }

    // ================================================================
    //  External Tools (Code Editor & Graphics Backend)
    // ================================================================

    private void DrawExternalTools(Paper paper, EditorSettings s)
    {
        string currentBackend = string.IsNullOrWhiteSpace(s.PreferredGraphicsBackend)
            ? "auto" : s.PreferredGraphicsBackend.ToLowerInvariant();
        int backendIndex = Array.IndexOf(s_backendValues, currentBackend);
        if (backendIndex < 0) backendIndex = 0;

        string currentEditor = string.IsNullOrWhiteSpace(s.ExternalCodeEditor)
            ? ExternalCodeEditor.Auto : s.ExternalCodeEditor;
        int editorIndex = Array.IndexOf(s_editorValues, currentEditor);
        if (editorIndex < 0) editorIndex = 0;

        EditorGUI.SectionHeader(paper, "pref_ext_code_hdr", "External Script Editor", first: true);
        EditorGUI.SettingsRow(paper, "pref_code_editor", Loc.Get("pref.code_editor"), () =>
            Origami.Dropdown(paper, "pref_code_editor_dd", editorIndex,
                v =>
                {
                    s.ExternalCodeEditor = s_editorValues[v];
                    s.Save();
                    ExternalCodeEditor.InvalidateCache();
                }, _editorOptions).Show());
        if (currentEditor == ExternalCodeEditor.Custom)
        {
            EditorGUI.SettingsRow(paper, "pref_code_editor_path", Loc.Get("pref.code_editor_path"), () =>
                Origami.TextField(paper, "pref_code_editor_path_v", s.ExternalCodeEditorCustomPath,
                    v => { s.ExternalCodeEditorCustomPath = v; s.Save(); ExternalCodeEditor.InvalidateCache(); }).Show());
            EditorGUI.SettingsRow(paper, "pref_code_editor_args", Loc.Get("pref.code_editor_args"), () =>
                Origami.TextField(paper, "pref_code_editor_args_v", s.ExternalCodeEditorCustomArgs,
                    v => { s.ExternalCodeEditorCustomArgs = v; s.Save(); }).Show());
        }
        using (paper.Row("pref_code_editor_note").Height(UnitValue.Auto).Margin(Origami.Current.Metrics.PaddingLarge, 0, 2, SP).Enter())
            paper.Box("pref_code_editor_note_t").IsNotInteractable()
                .Text(ExternalCodeEditor.DescribeResolved(), EditorTheme.DefaultFont)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft);

        EditorGUI.SectionHeader(paper, "pref_ext_gfx_hdr", "Graphics Backend");
        EditorGUI.SettingsRow(paper, "pref_gfx_backend", Loc.Get("pref.graphics_backend"), () =>
            Origami.Dropdown(paper, "pref_gfx_backend_dd", backendIndex,
                v =>
                {
                    s.PreferredGraphicsBackend = s_backendValues[v];
                    s.Save();
                }, _backendOptions).Show());
        using (paper.Row("pref_gfx_backend_note").Height(UnitValue.Auto).Margin(Origami.Current.Metrics.PaddingLarge, 0, 2, SP).Enter())
            paper.Box("pref_gfx_backend_note_t").IsNotInteractable()
                .Text(Loc.Get("pref.graphics_restart"), EditorTheme.DefaultFont)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft);
    }

    // ================================================================
    //  GI Cache & Maintenance
    // ================================================================

    private static void DrawGiCache(Paper paper, Scribe.FontFile font)
    {
        EditorGUI.SectionHeader(paper, "pref_gi_hdr", Loc.Get("pref.gi_cache_hdr"), first: true);
        EditorGUI.SettingsRow(paper, "pref_gi_backend", Loc.Get("pref.active_gpu_backend"), () =>
            paper.Box("pref_gi_backend_v").Height(EditorTheme.RowHeight)
                .Text(XEngine.Runtime.Graphics.Device.Backend.ToString(), font)
                .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft).IsNotInteractable());

        EditorGUI.SettingsRow(paper, "pref_clear_cache", Loc.Get("pref.clear_cache"), () =>
            Origami.Button(paper, "pref_clear_cache_b", $"{EditorIcons.ArrowsRotate}  {Loc.Get("pref.clear_cache_btn")}",
                () =>
                {
                    EditorApplication.Instance?.ClearEditorCache();
                    Toasts.Info(Loc.Get("pref.clear_cache"), Loc.Get("pref.clear_cache_done"));
                }).Width(200).Show());
    }

    // ================================================================
    //  Diagnostics & Editor Performance
    // ================================================================

    private static void DrawDiagnostics(Paper paper, Scribe.FontFile font, EditorSettings s)
    {
        EditorGUI.SectionHeader(paper, "pref_diag_hdr", Loc.Get("pref.diagnostics_hdr"), first: true);

        EditorGUI.SettingsToggle(paper, "pref_diag_fps", Loc.Get("pref.show_status_bar_perf"), s.ShowStatusBarPerf,
            v => { s.ShowStatusBarPerf = v; s.Save(); });

        EditorGUI.SettingsToggle(paper, "pref_on_demand", Loc.Get("pref.on_demand_rendering"), s.OnDemandRendering,
            v => { s.OnDemandRendering = v; s.Save(); });

        EditorGUI.SettingsRow(paper, "pref_diag_slice", Loc.Get("pref.asset_work_slice_budget"), () =>
            Origami.NumericField(paper, "pref_diag_slice_v", s.AssetWorkSliceBudgetMs,
                v => { s.AssetWorkSliceBudgetMs = Math.Clamp(v, 2, 100); s.Save(); }).Min(2).Max(100).Width(90).Show());

        EditorGUI.SectionHeader(paper, "pref_diag_crash_hdr", Loc.Get("pref.crash_reporting_hdr"));

        EditorGUI.SettingsToggle(paper, "pref_crash_redact", Loc.Get("pref.crash_redact_paths"),
            s.CrashRedactUserPaths, v => { s.CrashRedactUserPaths = v; s.Save(); });

        EditorGUI.SettingsToggle(paper, "pref_crash_edlog", Loc.Get("pref.crash_include_editor_log"),
            s.CrashIncludeEditorLogTail, v => { s.CrashIncludeEditorLogTail = v; s.Save(); });

        EditorGUI.SettingsRow(paper, "pref_crash_actions", Loc.Get("pref.crash_tools"), () =>
        {
            using (paper.Row("pref_crash_btns").Width(UnitValue.Auto).Height(EditorTheme.RowHeight).RowBetween(8).Enter())
            {
                Origami.Button(paper, "pref_open_reporter", Loc.Get("menu.help.report_bug"),
                    () => Popups.BugReporterDialog.Open()).Width(130).Show();
                Origami.Button(paper, "pref_open_crashes", Loc.Get("menu.help.open_crashes"),
                    () => Core.BugReport.CrashHandler.OpenCrashesFolder()).Width(150).Show();
            }
        });

        EditorGUI.SectionHeader(paper, "pref_diag_inc_hdr", Loc.Get("pref.incremental_ui_caching"));
        DrawStatusBadgeRow(paper, font, "pref_inc_core", "Shell / Hierarchy / Project / Viewports",
            Program.ShellPaintIncremental && Program.HierarchyPaintIncremental && Program.ProjectPaintIncremental
            && Program.ScenePaintIncremental && Program.GamePaintIncremental);
        DrawStatusBadgeRow(paper, font, "pref_inc_insp", "Inspector & Console",
            Program.InspectorPaintIncremental && Program.ConsolePaintIncremental);
        DrawStatusBadgeRow(paper, font, "pref_inc_anim", "Animation / Animator / Timeline",
            Program.AnimationPaintIncremental && Program.AnimatorPaintIncremental && Program.TimelinePaintIncremental);
        DrawStatusBadgeRow(paper, font, "pref_inc_diag", "Profiler & Settings / Diagnostics",
            Program.ProfilerPaintIncremental && Program.SettingsPaintIncremental);
        DrawStatusBadgeRow(paper, font, "pref_inc_font", "Pixel-Grid Font Rasterization (<= 28px)",
            s.PixelGridFontRasterization);
    }

    private static void DrawStatusBadgeRow(Paper paper, Scribe.FontFile font, string id, string label, bool enabled)
    {
        EditorGUI.SettingsRow(paper, id, label, () =>
            paper.Box(UiId.Cat(id, "_v")).Width(96).Height(EditorTheme.RowHeight - 6f)
                .Rounded(EditorTheme.Roundness)
                .BackgroundColor(enabled ? EditorTheme.Selected : EditorTheme.Neutral500)
                .Text(enabled ? "Enabled" : "Disabled", font)
                .TextColor(enabled ? Color.White : EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleCenter).IsNotInteractable());
    }

    // ================================================================
    //  Shortcuts
    // ================================================================

    private void DrawShortcuts(Paper paper, Scribe.FontFile font, float w,
        IReadOnlyList<ShortcutDefinition> shortcuts, string query)
    {
        var m = Origami.Current.Metrics;

        // Handle rebinding input each frame (zero-alloc over cached s_allKeyCodes).
        if (_rebindingId != null)
        {
            ShortcutManager.IsRebinding = true;

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _rebindingId = null;
                ShortcutManager.IsRebinding = false;
            }
            else
            {
                for (int i = 0; i < s_allKeyCodes.Length; i++)
                {
                    KeyCode key = s_allKeyCodes[i];
                    if (key == KeyCode.Unknown || key == KeyCode.Escape) continue;
                    if (key is KeyCode.ShiftLeft or KeyCode.ShiftRight
                        or KeyCode.ControlLeft or KeyCode.ControlRight
                        or KeyCode.AltLeft or KeyCode.AltRight
                        or KeyCode.SuperLeft or KeyCode.SuperRight) continue;

                    if (Input.GetKeyDown(key))
                    {
                        var binding = new ShortcutBinding(key, Input.IsCtrlPressed, Input.IsShiftPressed, Input.IsAltPressed);
                        ShortcutManager.SetOverride(_rebindingId, binding);
                        _rebindingId = null;
                        ShortcutManager.IsRebinding = false;
                        break;
                    }
                }
            }
        }

        bool hasAnyShortcutMatch = false;
        for (int i = 0; i < shortcuts.Count; i++)
        {
            if (ShortcutMatches(query, shortcuts[i])) { hasAnyShortcutMatch = true; break; }
        }
        bool showShortcutSection = CategoryMatchesPreferenceSearch(query, Loc.Get("pref.shortcuts"), hasAnyShortcutMatch);
        if (showShortcutSection)
        {
            EditorGUI.SectionHeader(paper, "pref_sc_hdr", Loc.Get("pref.shortcuts"), first: true);
            paper.Box("pref_sc_sp1").Height(EditorTheme.Spacing * 2);
        }

        bool showResetAll = MatchesPreferenceSearch(query, Loc.Get("pref.reset_all"), "reset all");
        if (showResetAll)
        {
            using (paper.Row("pref_sc_actions").Height(EditorTheme.RowHeight).ChildLeft(m.PaddingLarge).Enter())
                Origami.Button(paper, "pref_sc_reset_all", $"{EditorIcons.RotateLeft}  {Loc.Get("pref.reset_all")}", () => ShortcutManager.ClearAllOverrides()).Width(200).Show();
        }

        if (showResetAll && showShortcutSection)
            paper.Box("pref_sc_sp2").Height(EditorTheme.Padding * 2);

        string? lastCategory = null;
        for (int i = 0; i < shortcuts.Count; i++)
        {
            var shortcut = shortcuts[i];
            if (!ShortcutMatches(query, shortcut))
                continue;

            if (shortcut.Category != lastCategory)
            {
                lastCategory = shortcut.Category;
                EditorGUI.SectionHeader(paper, $"pref_sc_cat_{lastCategory}", lastCategory);
            }

            bool isRebinding = _rebindingId == shortcut.Id;
            bool isOverridden = shortcut.Override != null;
            string bindDisplay = isRebinding
                ? Loc.Get("pref.press_key")
                : ShortcutManager.GetDisplayString(shortcut.Binding);

            using (paper.Row($"pref_sc_{shortcut.Id}")
                .Height(EditorTheme.RowHeight)
                .ChildLeft(m.PaddingLarge).RowBetween(EditorTheme.Spacing * 2)
                .Enter())
            {
                paper.Box($"pref_sc_name_{shortcut.Id}")
                    .Width(w * 0.4f).Height(EditorTheme.RowHeight)
                    .Text(shortcut.DisplayName, font)
                    .TextColor(EditorTheme.Ink400)
                    .FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleLeft);

                paper.Box($"pref_sc_bind_{shortcut.Id}")
                    .Width(160).Height(EditorTheme.RowHeight - 4).Rounded(EditorTheme.Roundness)
                    .BackgroundColor(isRebinding ? EditorTheme.Accent : EditorTheme.Neutral600)
                    .BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                    .Hovered.BackgroundColor(isRebinding ? EditorTheme.Accent : EditorTheme.Neutral700).BorderColor(EditorTheme.BorderStrong).End()
                    .Text(bindDisplay, font)
                    .TextColor(isRebinding ? Color.White : (isOverridden ? EditorTheme.AccentText : EditorTheme.Ink600))
                    .FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter)
                    .OnClick(shortcut.Id, (id, _) =>
                    {
                        _rebindingId = _rebindingId == id ? null : id;
                        ShortcutManager.IsRebinding = _rebindingId != null;
                    });

                if (isOverridden)
                {
                    paper.Box($"pref_sc_rst_{shortcut.Id}")
                        .Width(50).Height(EditorTheme.RowHeight - 4).Rounded(EditorTheme.Roundness)
                        .BackgroundColor(EditorTheme.Neutral600)
                        .BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                        .Hovered.BackgroundColor(EditorTheme.Neutral700).BorderColor(EditorTheme.BorderStrong).End()
                        .Text(Loc.Get("inspector.reset"), font)
                        .TextColor(EditorTheme.Ink600)
                        .FontSize(EditorTheme.FontSizeSmall)
                        .Alignment(TextAlignment.MiddleCenter)
                        .OnClick(shortcut.Id, (id, _) => ShortcutManager.ClearOverride(id));
                }
            }
        }
    }
}
