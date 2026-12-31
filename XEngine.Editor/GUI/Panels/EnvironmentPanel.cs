// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Linq;
using System.Text.Json.Nodes;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using static XEngine.Editor.GUI.EditorGUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.Editor.Lightmapping;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using GiMethod = XEngine.Runtime.Rendering.GiMethod;
using GiQuality = XEngine.Runtime.Rendering.GiQuality;
using XEngine.Vector;

using Color = System.Drawing.Color;
using VColor = XEngine.Vector.Color;
namespace XEngine.Editor.GUI.Panels;

public class EnvironmentPanel : DockPanel, IScriptReloadCleanup
{
    private UiPaperSubtreeRegion? _contentPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(4 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(8 * 1024 * 1024);
    private string? _cachedLocale;
    private readonly (string id, string label, string icon)[] _localizedCats = new (string, string, string)[5];
    private readonly string[] _localizedLabels = new string[5];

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

    private void EnsureLocalizedCategories()
    {
        string locale = Loc.CurrentLocale;
        if (string.Equals(_cachedLocale, locale, StringComparison.Ordinal)) return;
        _cachedLocale = locale;
        for (int i = 0; i < Cats.Length; i++)
        {
            string label = Loc.Get(Cats[i].label);
            _localizedCats[i] = (Cats[i].id, label, Cats[i].icon);
            _localizedLabels[i] = label;
        }
    }
    private const float ToolbarHeight = 34f;
    private const float CompactBreakpoint = 700f;
    private const float CompactCategoryWidth = 190f;

    [MenuItem("Window/Rendering/Lighting", priority: 1)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(EnvironmentPanel));

    public override string Title => "Lighting";
    public override string Icon => EditorIcons.Sun;
    public override Float2 MinimumSize => new(390f, 390f);

    internal string SelectedCategory => _cat;
    internal static bool IsCompactWidth(float width) => width < CompactBreakpoint;
    internal static bool IsCategory(string value)
        => value is "sky" or "fog" or "ambient" or "gi" or "lightmap";

    private readonly LightmapBakeService _bake = new();
    private string _cat = "sky";

    // label holds a localization key, resolved via Loc.Get at render (see the Sidebar call).
    private static readonly (string id, string label, string icon)[] Cats =
    {
        ("sky",      "env.tab_sky",      EditorIcons.Sun),
        ("fog",      "env.tab_fog",      EditorIcons.Cloud),
        ("ambient",  "env.tab_ambient",  EditorIcons.Lightbulb),
        ("gi",       "env.tab_gi",       EditorIcons.CircleHalfStroke),
        ("lightmap", "env.tab_lightmap", EditorIcons.TableCellsLarge),
    };

    private static VColor ToColor(Float4 f) => new((float)f.X, (float)f.Y, (float)f.Z, (float)f.W);
    private static Float4 ToF4(VColor c) => new(c.R, c.G, c.B, c.A);

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        _bake.Poll();

        var chrome = EditorTheme.SettingsChrome;
        bool compact = IsCompactWidth(width);
        float bodyHeight = MathF.Max(1f, height - ToolbarHeight - 1f);
        var scene = Scene.Current;
        if (scene == null)
        {
            using (paper.Column("env_root_empty").Width(width).Height(height).Clip().Enter())
            {
                DrawToolbar(paper, font, width, compact, chrome);
                paper.Box("env_toolbar_divider_empty").Height(1).BackgroundColor(chrome.Divider).IsNotInteractable();
                EditorGUI.EmptyState(paper, "env_noscene", Loc.Get("selector.no_scene"), font);
            }
            return;
        }

        // Snapshot the scene only while the settings surface is receiving an edit. This keeps
        // environment controls undoable without serializing the full scene on every idle frame.
        Undo.SnapshotIfInteracting(scene, paper);

        using (paper.Column("env_root").Width(width).Height(height).Clip().Enter())
        {
            DrawToolbar(paper, font, width, compact, chrome);
            paper.Box("env_toolbar_divider").Height(1).BackgroundColor(chrome.Divider).IsNotInteractable();

            EnsureLocalizedCategories();
            if (compact)
            {
                using (paper.Column("env_compact_body").Width(width).Height(bodyHeight).Clip().Enter())
                {
                    DrawCompactCategoryPicker(paper, _localizedCats, chrome);
                    DrawEnvironmentContent(paper, width, bodyHeight, font, scene);
                }
            }
            else
            {
                using (paper.Row("env_body").Width(width).Height(bodyHeight).Clip().Enter())
                {
                    float side = EditorGUI.Sidebar(paper, "env_side", _localizedCats, _cat, c => _cat = c,
                        width: chrome.RailWidth, rowHeight: chrome.RailRowHeight);
                    paper.Box("env_vdiv").Width(1).BackgroundColor(chrome.Divider).IsNotInteractable();
                    DrawEnvironmentContent(paper, width - side - 1f, bodyHeight, font, scene);
                }
            }
        }
    }

    public override bool SerializeState(JsonObject state)
    {
        state["category"] = _cat;
        state["compactBreakpoint"] = CompactBreakpoint;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state["category"] is JsonValue value
            && value.TryGetValue<string>(out string? category)
            && category != null && IsCategory(category))
            _cat = category;
    }

    private void DrawToolbar(Paper paper, Scribe.FontFile font, float width, bool compact,
        OrigamiSettingsChromeStyle chrome)
    {
        using (paper.Row("env_toolbar").Width(width).Height(ToolbarHeight)
            .Padding(chrome.RailPadding, chrome.RailPadding, 5, 5).RowBetween(6)
            .BackgroundColor(chrome.ToolbarBackground).Enter())
        {
            paper.Box("env_toolbar_title").Height(ToolbarHeight - 10).Margin(2, 0, 0, 0)
                .Text(EditorSceneManager.LoadedSceneCount > 1 && Scene.Current != null
                    ? $"{EditorIcons.Sun}  Lighting  (Active Scene: {Scene.Current.Name})"
                    : $"{EditorIcons.Sun}  Lighting", font).TextColor(chrome.Text)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft)
                .IsNotInteractable();
            if (compact)
            {
                Origami.Dropdown(paper, "env_compact_category", CategoryIndex(),
                    SelectCategoryIndex, CategoryLabels()).Width(CompactCategoryWidth)
                    .Height(ToolbarHeight - 10).Show();
            }
            paper.Box("env_toolbar_spacer").Width(UnitValue.StretchOne).IsNotInteractable();
            Origami.Button(paper, "env_undo", EditorIcons.ArrowRotateLeft, Undo.PerformUndo)
                .Width(28).Height(ToolbarHeight - 10).Disabled(!Undo.CanUndo)
                .Tooltip("Undo lighting change").Show();
            Origami.Button(paper, "env_redo", EditorIcons.ArrowRotateRight, Undo.PerformRedo)
                .Width(28).Height(ToolbarHeight - 10).Disabled(!Undo.CanRedo)
                .Tooltip("Redo lighting change").Show();
        }
    }

    private void DrawCompactCategoryPicker(Paper paper, (string id, string label, string icon)[] cats,
        OrigamiSettingsChromeStyle chrome)
    {
        // The picker lives in the toolbar; this spacer preserves the Unity settings-window
        // rhythm while keeping the narrow layout to a single content column.
        paper.Box("env_compact_hint").Height(1).BackgroundColor(chrome.Divider).IsNotInteractable();
    }

    private void DrawEnvironmentContent(Paper paper, float width, float height, Scribe.FontFile font, Scene scene)
    {
        Origami.ScrollView(paper, "env_scroll", MathF.Max(1f, width), height).Body(() =>
        {
            using (paper.Column("env_content").Height(UnitValue.Auto).Padding(0, 0, 8, 12).Enter())
            {
                AttachPaintRegion(paper);
                switch (_cat)
                {
                    case "fog":      DrawFogSection(paper, "env_fog", font, scene); break;
                    case "ambient":  DrawAmbientSection(paper, "env_amb", font, scene); break;
                    case "gi":       DrawGiSection(paper, "env_gi", font, scene); break;
                    case "lightmap": DrawLightmappingSection(paper, "env_lm", font, scene); break;
                    default:         DrawSkyboxSection(paper, "env_sky", font, scene); break;
                }
            }
        });
    }

    private int CategoryIndex() => _cat switch
    {
        "fog" => 1,
        "ambient" => 2,
        "gi" => 3,
        "lightmap" => 4,
        _ => 0,
    };

    private void SelectCategoryIndex(int index)
    {
        if ((uint)index < (uint)Cats.Length) _cat = Cats[index].id;
    }

    private string[] CategoryLabels()
    {
        EnsureLocalizedCategories();
        return _localizedLabels;
    }

    private void DrawSkyboxSection(Paper paper, string id, Scribe.FontFile font, Scene scene)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h", Loc.Get("env.skybox"), first: true);

        var sky = scene.Skybox;
        void Dirty() { scene.Skybox = sky; EditorSceneManager.MarkDirty(); }

        EditorGUI.SettingsRow(paper, $"{id}_mode", Loc.Get("env.mode"), () =>
            Origami.EnumDropdown(paper, $"{id}_mode_v", sky.Mode, v => { sky.Mode = v; Dirty(); }).Show());

        switch (sky.Mode)
        {
            case Scene.SkyboxMode.SolidColor:
                EditorGUI.SettingsRow(paper, $"{id}_solid", Loc.Get("env.color"), () =>
                    Origami.ColorField(paper, $"{id}_solid_v", sky.SolidColor, v => { sky.SolidColor = v; Dirty(); }).Show());
                break;

            case Scene.SkyboxMode.Gradient:
                EditorGUI.SettingsRow(paper, $"{id}_top", Loc.Get("env.top_color"), () =>
                    Origami.ColorField(paper, $"{id}_top_v", sky.GradientTop, v => { sky.GradientTop = v; Dirty(); }).Show());
                EditorGUI.SettingsRow(paper, $"{id}_bot", Loc.Get("env.bottom_color"), () =>
                    Origami.ColorField(paper, $"{id}_bot_v", sky.GradientBottom, v => { sky.GradientBottom = v; Dirty(); }).Show());
                EditorGUI.SettingsRow(paper, $"{id}_exp", Loc.Get("env.exponent"), () =>
                    Origami.Slider(paper, $"{id}_exp_v", sky.GradientExponent, v => { sky.GradientExponent = v; Dirty(); }, 0.1f, 5f).Show());
                break;

            case Scene.SkyboxMode.Material:
                EditorGUI.SettingsRow(paper, $"{id}_mat", Loc.Get("env.material"), () =>
                    PropertyGridUtils.DrawField(paper, $"{id}_mat_v", "", typeof(AssetRef<Material>), sky.CustomMaterial,
                        v => { sky.CustomMaterial = (AssetRef<Material>)v!; Dirty(); }, 0));
                break;

            case Scene.SkyboxMode.Procedural:
                paper.Box($"{id}_hint").Height(20).Margin(Origami.Current.Metrics.PaddingLarge, 0, 0, 0)
                    .Text(Loc.Get("env.sun_auto"), font)
                    .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                break;
        }
    }

    private void DrawFogSection(Paper paper, string id, Scribe.FontFile font, Scene scene)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h", Loc.Get("env.fog"), first: true);

        var fog = scene.Fog;
        void Dirty() { scene.Fog = fog; EditorSceneManager.MarkDirty(); }

        EditorGUI.SettingsRow(paper, $"{id}_mode", Loc.Get("env.mode"), () =>
            Origami.EnumDropdown(paper, $"{id}_mode_v", fog.Mode, v => { fog.Mode = v; Dirty(); }).Show());

        if (fog.Mode != Scene.FogParams.FogMode.Off)
        {
            EditorGUI.SettingsRow(paper, $"{id}_color", Loc.Get("env.color"), () =>
                Origami.ColorField(paper, $"{id}_color_v", fog.Color, v => { fog.Color = v; Dirty(); }).Show());

            if (fog.Mode == Scene.FogParams.FogMode.Linear)
            {
                EditorGUI.SettingsRow(paper, $"{id}_start", Loc.Get("env.start_distance"), () =>
                    Origami.NumericField<float>(paper, $"{id}_start_v", fog.Start, v => { fog.Start = v; Dirty(); }).Show());
                EditorGUI.SettingsRow(paper, $"{id}_end", Loc.Get("env.end_distance"), () =>
                    Origami.NumericField<float>(paper, $"{id}_end_v", fog.End, v => { fog.End = v; Dirty(); }).Show());
            }
            else
            {
                EditorGUI.SettingsRow(paper, $"{id}_density", Loc.Get("env.density"), () =>
                    Origami.Slider(paper, $"{id}_density_v", fog.Density, v => { fog.Density = v; Dirty(); }, 0f, 0.1f).Format("F4").Show());
            }
        }
    }

    private void DrawAmbientSection(Paper paper, string id, Scribe.FontFile font, Scene scene)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h", Loc.Get("env.ambient_lighting"), first: true);

        var ambient = scene.Ambient;
        void Dirty() { scene.Ambient = ambient; EditorSceneManager.MarkDirty(); }

        EditorGUI.SettingsRow(paper, $"{id}_mode", Loc.Get("env.mode"), () =>
            Origami.EnumDropdown(paper, $"{id}_mode_v", ambient.Mode, v => { ambient.Mode = v; Dirty(); }).Show());

        EditorGUI.SettingsRow(paper, $"{id}_str", Loc.Get("env.strength"), () =>
            Origami.Slider(paper, $"{id}_str_v", ambient.Strength, v => { ambient.Strength = v; Dirty(); }, 0f, 5f).Show());

        if (ambient.Mode == Scene.AmbientLightParams.AmbientMode.Uniform)
        {
            EditorGUI.SettingsRow(paper, $"{id}_color", Loc.Get("env.color"), () =>
                Origami.ColorField(paper, $"{id}_color_v", ToColor(ambient.Color), v => { ambient.Color = ToF4(v); Dirty(); }).Show());
        }
        else
        {
            EditorGUI.SettingsRow(paper, $"{id}_sky", Loc.Get("env.sky_color"), () =>
                Origami.ColorField(paper, $"{id}_sky_v", ToColor(ambient.SkyColor), v => { ambient.SkyColor = ToF4(v); Dirty(); }).Show());
            EditorGUI.SettingsRow(paper, $"{id}_gnd", Loc.Get("env.ground_color"), () =>
                Origami.ColorField(paper, $"{id}_gnd_v", ToColor(ambient.GroundColor), v => { ambient.GroundColor = ToF4(v); Dirty(); }).Show());
        }
    }

    private void DrawGiSection(Paper paper, string id, Scribe.FontFile font, Scene scene)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h", Loc.Get("env.gi"), first: true);

        var gi = scene.Gi;
        void Dirty() { scene.Gi = gi; EditorSceneManager.MarkDirty(); }

        // Both implementations own the same indirect lighting pass. Allow either
        // one to be enabled directly, even when a new scene has all GI disabled.
        void SelectMethod(GiMethod method, bool active)
        {
            if (active && gi.Method != method)
            {
                gi.Method = method;
                gi.DebugView = 0;
            }
            gi.Enable = active;
            Dirty();
        }
        EditorGUI.SettingsToggle(paper, $"{id}_surface", Loc.Get("env.gi_surface"),
            gi.Enable && gi.Method == GiMethod.SurfaceCache, v => SelectMethod(GiMethod.SurfaceCache, v));
        EditorGUI.SettingsToggle(paper, $"{id}_en", Loc.Get("env.gi_screen"),
            gi.Enable && gi.Method == GiMethod.ScreenSpace, v => SelectMethod(GiMethod.ScreenSpace, v));
        if (gi.Method == GiMethod.RayTraced)
            EditorGUI.SettingsToggle(paper, $"{id}_rt", Loc.Get("env.gi_enable"), gi.Enable, v => { gi.Enable = v; Dirty(); });

        if (!gi.Enable)
            return;

        EditorGUI.SettingsRow(paper, $"{id}_int", Loc.Get("env.strength"), () =>
            Origami.Slider(paper, $"{id}_int_v", gi.Intensity, v => { gi.Intensity = v; Dirty(); }, 0f, 4f).Show());
        if (gi.Method == GiMethod.SurfaceCache)
        {
            string[] levels = [Loc.Get("env.gi_low"), Loc.Get("env.gi_medium"), Loc.Get("env.gi_high"),
                Loc.Get("env.gi_ultra"), Loc.Get("pref.custom")];
            EditorGUI.SettingsRow(paper, $"{id}_quality", Loc.Get("env.quality"), () =>
                Origami.Dropdown(paper, $"{id}_quality_v", (int)gi.Quality, v => { gi.Quality = (GiQuality)v; Dirty(); }, levels).Show());
            EditorGUI.SettingsRow(paper, $"{id}_size", Loc.Get("env.gi_extent"), () =>
                Origami.NumericField<float>(paper, $"{id}_size_v", gi.CacheSize,
                    v => { gi.CacheSize = Math.Clamp(v, 1f, 65536f); Dirty(); }).Min(1).Max(65536).Show());
            EditorGUI.SettingsRow(paper, $"{id}_updates", Loc.Get("env.gi_updates"), () =>
                Origami.NumericField<int>(paper, $"{id}_updates_v", gi.CacheUpdatesPerFrame,
                    v => { gi.CacheUpdatesPerFrame = Math.Clamp(v, 1, 262144); Dirty(); }).Min(1).Max(262144).Show());
            EditorGUI.SettingsToggle(paper, $"{id}_bounce", Loc.Get("env.gi_bounce"), gi.MultiBounce, v => { gi.MultiBounce = v; Dirty(); });
            EditorGUI.SettingsRow(paper, $"{id}_detail", Loc.Get("env.gi_detail"), () =>
                Origami.Slider(paper, $"{id}_detail_v", gi.ScreenDetail, v => { gi.ScreenDetail = v; Dirty(); }, 0f, 1f).Show());
            EditorGUI.SettingsToggle(paper, $"{id}_indirect", Loc.Get("env.gi_dbg_irradiance"), gi.DebugView != 0,
                v => { gi.DebugView = v ? 1 : 0; Dirty(); });
            return;
        }
        EditorGUI.SettingsRow(paper, $"{id}_rad", Loc.Get("env.gi_radius"), () =>
            Origami.Slider(paper, $"{id}_rad_v", gi.Radius, v => { gi.Radius = v; Dirty(); }, 0.25f, 16f).Show());
        EditorGUI.SettingsRow(paper, $"{id}_res", Loc.Get("env.gi_resolution"), () =>
            Origami.IntSlider(paper, $"{id}_res_v", gi.Resolution, v => { gi.Resolution = v; Dirty(); }, 0, 2).Show());
        EditorGUI.SettingsRow(paper, $"{id}_psp", Loc.Get("env.gi_probe_spacing"), () =>
            Origami.Slider(paper, $"{id}_psp_v", gi.ProbeSpacing, v => { gi.ProbeSpacing = v; Dirty(); }, 0.5f, 8f).Show());
        EditorGUI.SettingsRow(paper, $"{id}_ppf", Loc.Get("env.gi_probes_frame"), () =>
            Origami.IntSlider(paper, $"{id}_ppf_v", gi.ProbesPerFrame, v => { gi.ProbesPerFrame = v; Dirty(); }, 1, 32).Show());

        EditorGUI.SectionHeader(paper, $"{id}_h_denoise", Loc.Get("env.denoise"));

        EditorGUI.SettingsToggle(paper, $"{id}_tmp", Loc.Get("env.gi_temporal"), gi.UseTemporal, v => { gi.UseTemporal = v; Dirty(); });
        if (gi.UseTemporal)
            EditorGUI.SettingsRow(paper, $"{id}_rsp", Loc.Get("env.gi_response"), () =>
                Origami.Slider(paper, $"{id}_rsp_v", gi.TemporalResponse, v => { gi.TemporalResponse = v; Dirty(); }, 0f, 0.98f).Show());
        EditorGUI.SettingsRow(paper, $"{id}_blr", Loc.Get("env.gi_blur"), () =>
            Origami.Slider(paper, $"{id}_blr_v", gi.BlurRadius, v => { gi.BlurRadius = v; Dirty(); }, 0f, 4f).Show());

        EditorGUI.SectionHeader(paper, $"{id}_h_dbg", Loc.Get("env.gi_debug"));
        string[] debugNames = [Loc.Get("env.gi_dbg_off"), Loc.Get("env.gi_dbg_irradiance"), Loc.Get("env.gi_dbg_albedo"), Loc.Get("env.gi_dbg_validity"), Loc.Get("env.gi_dbg_probes")];
        EditorGUI.SettingsRow(paper, $"{id}_dbg", Loc.Get("env.gi_debug"), () =>
            Origami.Dropdown(paper, $"{id}_dbg_v", gi.DebugView, v => { gi.DebugView = v; Dirty(); }, debugNames).Show());
    }

    private void DrawLightmappingSection(Paper paper, string id, Scribe.FontFile font, Scene scene)
    {
        // IsBaking alone doesn't say WHICH scene it's for - only one bake can run at a time, so
        // switching to a different scene while it's in flight must not show this scene as baking too.
        bool baking = _bake.IsBaking && _bake.TargetScene == scene;
        var s = scene.LightmapBake;
        void Touch() => EditorSceneManager.MarkDirty();

        EditorGUI.SectionHeader(paper, $"{id}_h_res", Loc.Get("game.resolution"), first: true);

        string[] backendNames = ["Auto (GPU RT / CPU)", "GPU Ray Tracing", "CPU Photonic"];
        EditorGUI.SettingsRow(paper, $"{id}_backend", "Bake Backend", () =>
            Origami.Dropdown(paper, $"{id}_backend_v", (int)s.Backend, v =>
            {
                if (!baking) { s.Backend = (Scene.LightmapBakeBackend)v; Touch(); }
            }, backendNames).Show());

        EditorGUI.SettingsRow(paper, $"{id}_size", Loc.Get("env.atlas_size"), () =>
            Origami.IntSlider(paper, $"{id}_size_v", s.AtlasSize, v => { if (!baking) { s.AtlasSize = v; Touch(); } }, 256, 4096).Show());
        EditorGUI.SettingsRow(paper, $"{id}_tpu", Loc.Get("env.texels_unit"), () =>
            Origami.Slider(paper, $"{id}_tpu_v", s.TexelsPerUnit, v => { if (!baking) { s.TexelsPerUnit = v; Touch(); } }, 1f, 100f).Format("F0").Show());
        EditorGUI.SettingsRow(paper, $"{id}_dil", Loc.Get("env.padding_dilate"), () =>
            Origami.IntSlider(paper, $"{id}_dil_v", s.DilatePixels, v => { if (!baking) { s.DilatePixels = v; Touch(); } }, 0, 16).Show());

        EditorGUI.SectionHeader(paper, $"{id}_h_qual", Loc.Get("env.quality"));

        EditorGUI.SettingsRow(paper, $"{id}_bnc", Loc.Get("env.bounces"), () =>
            Origami.IntSlider(paper, $"{id}_bnc_v", s.Bounces, v => { if (!baking) { s.Bounces = v; Touch(); } }, 0, 8).Show());
        EditorGUI.SettingsRow(paper, $"{id}_smp", Loc.Get("env.indirect_samples"), () =>
            Origami.IntSlider(paper, $"{id}_smp_v", s.Samples, v => { if (!baking) { s.Samples = v; Touch(); } }, 1, 1024).Show());
        EditorGUI.SettingsRow(paper, $"{id}_psmp", Loc.Get("env.probe_samples"), () =>
            Origami.IntSlider(paper, $"{id}_psmp_v", s.ProbeSamples, v => { if (!baking) { s.ProbeSamples = v; Touch(); } }, 16, 2048).Show());
        EditorGUI.SettingsToggle(paper, $"{id}_cull", Loc.Get("env.backface_cull"), s.DoBackfaceCull, v => { if (!baking) { s.DoBackfaceCull = v; Touch(); } });
        EditorGUI.SettingsToggle(paper, $"{id}_dn", Loc.Get("env.denoise"), s.Denoise, v => { if (!baking) { s.Denoise = v; Touch(); } });
        if (s.Denoise)
            EditorGUI.SettingsRow(paper, $"{id}_dnr", Loc.Get("env.denoise_radius"), () =>
                Origami.IntSlider(paper, $"{id}_dnr_v", s.DenoiseRadius, v => { if (!baking) { s.DenoiseRadius = v; Touch(); } }, 1, 8).Show());

        EditorGUI.SectionHeader(paper, $"{id}_h_env", Loc.Get("panel.environment"));
        EditorGUI.SettingsToggle(paper, $"{id}_sky", Loc.Get("env.bake_sky_gi"), s.BakeSkyLighting, v => { if (!baking) { s.BakeSkyLighting = v; Touch(); } });

        EditorGUI.SectionHeader(paper, $"{id}_h_adv", Loc.Get("env.advanced"));
        EditorGUI.SettingsRow(paper, $"{id}_rr", Loc.Get("env.russian_roulette"), () =>
            Origami.Slider(paper, $"{id}_rr_v", s.RussianRoulette, v => { if (!baking) { s.RussianRoulette = v; Touch(); } }, 0f, 1f).Show());
        EditorGUI.SettingsToggle(paper, $"{id}_alb", Loc.Get("env.ignore_albedo"), s.IgnoreAlbedo, v => { if (!baking) { s.IgnoreAlbedo = v; Touch(); } });

        DrawBakeCard(paper, id, font, scene, s, baking);
    }

    private void DrawBakeCard(Paper paper, string id, Scribe.FontFile font, Scene scene,
        Scene.LightmapBakeSettings s, bool baking)
    {
        var m = Origami.Current.Metrics;
        var semi = EditorTheme.FontSemiBold ?? font;
        bool hasBaked = LightmapBakeService.HasBakedData(scene);

        using (paper.Column($"{id}_card").Height(UnitValue.Auto).Margin(m.PaddingLarge, m.PaddingLarge, 16, 0)
            .Padding(12, 12, 12, 12).Rounded(9).BackgroundColor(EditorTheme.Glass)
            .BorderColor(EditorTheme.BorderSoft).BorderWidth(1).ColBetween(10).Enter())
        {
            if (baking)
            {
                Origami.ProgressBar(paper, $"{id}_pb", _bake.Progress).Show();
                paper.Box($"{id}_status").Height(18)
                    .Text($"{_bake.Status}  ({_bake.Progress * 100f:F0}%)", font)
                    .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                EditorGUI.CtaButton(paper, $"{id}_cancel", $"{EditorIcons.Xmark}  {Loc.Get("common.cancel")}", EditorTheme.Red400, () => _bake.Cancel(), height: 34f);
            }
            else
            {
                using (paper.Row($"{id}_info").Height(UnitValue.Auto).MinHeight(18).RowBetween(8).Enter())
                {
                    paper.Box($"{id}_info_i").Width(14).Height(18).Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                        .Text(hasBaked ? EditorIcons.Check : EditorIcons.Sun, font)
                        .TextColor(hasBaked ? EditorTheme.Green400 : EditorTheme.Ink300)
                        .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
                    string resolvedBackend = LightmapBakeService.ResolveBackend(s.Backend) == Scene.LightmapBakeBackend.GpuRayTracing
                        ? "GPU RT"
                        : "CPU";
                    paper.Box($"{id}_info_t").Height(18).IsNotInteractable()
                        .Text($"{resolvedBackend}  ·  {s.AtlasSize}px atlas  ·  {s.Bounces} bounce{(s.Bounces == 1 ? "" : "s")}  ·  {s.TexelsPerUnit:F0} texels/unit", font)
                        .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                }

                using (paper.Row($"{id}_btns").Height(34).RowBetween(8).Enter())
                {
                    EditorGUI.CtaButton(paper, $"{id}_bake", $"{EditorIcons.Sun}  {Loc.Get("env.generate_lighting")}", EditorTheme.Accent,
                        () =>
                        {
                            if (_bake.IsBaking)
                            {
                                Toasts.Warning(Loc.Get("env.toast_bake_busy"), Loc.Get("env.toast_bake_busy_msg"));
                                return;
                            }
                            _bake.Start(scene, scene.LightmapBake);
                        }, grow: true, height: 34f);
                    if (hasBaked)
                        ChipButton(paper, $"{id}_clear", Loc.Get("console.clear"), () => _bake.Clear(scene));
                }
            }
        }
    }

    private static void ChipButton(Paper paper, string id, string label, Action onClick)
    {
        var font = EditorTheme.DefaultFont;
        paper.Box(id).Width(UnitValue.Auto).Height(34).Rounded(9).Padding(14, 14, 0, 0)
            .BackgroundColor(EditorTheme.Glass).BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
            .Hovered.BorderColor(EditorTheme.BorderStrong).End()
            .Text(label, font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter)
            .OnClick(0, (_, _) => onClick());
    }
}
