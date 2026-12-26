using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.RHI;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Scribe;
using XEngine.Vector;

using Color = System.Drawing.Color;
using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

/// <summary>The Game View's collapsible statistics overlay.</summary>
public partial class GameViewPanel
{
    private const float StatsPanelTopInset = 35f;
    private const float StatsPanelHorizontalPadding = 12f;
    private const float StatsPanelVerticalPadding = 8f;
    private const float StatsInitialContentHeight = 256f;
    private float _statsContentHeight = StatsInitialContentHeight;
    private Action<ElementHandle, Rect>? _statsContentLayoutCallback;
    private OrigamiTheme? _statsFoldoutTheme;
    private OrigamiTheme? _statsFoldoutSourceTheme;
    private FontFile? _statsFoldoutBoldFont;

    private void DrawStats(Paper paper, FontFile font, float rightEdge, float top, float displayW, float panelHeight)
    {
        const float rowHeight = 13f;
        float panelWidth = MathF.Max(180f, MathF.Min(300f, displayW - 24f));
        float x = MathF.Max(0f, rightEdge - panelWidth - 15f);
        float y = Math.Clamp(top + StatsPanelTopInset, 0f, MathF.Max(0f, panelHeight - StatsPanelTopInset));
        float availableContentHeight = MathF.Max(1f, panelHeight - y - StatsPanelVerticalPadding);
        float contentHeight = float.IsFinite(_statsContentHeight)
            ? MathF.Max(1f, _statsContentHeight)
            : StatsInitialContentHeight;
        float scrollHeight = MathF.Min(contentHeight, availableContentHeight);
        float outerHeight = scrollHeight + StatsPanelVerticalPadding;
        const float fontSize = 12f;
        RenderStats.Frame stats = _gameStats;

        using (paper.Column("gv_stats")
            .PositionType(PositionType.SelfDirected)
            .Position(x, y)
            .Width(panelWidth).Height(outerHeight)
            .BackgroundColor(EditorTheme.WithAlpha(EditorTheme.Neutral200, 232))
            .BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
            .Rounded(EditorTheme.Roundness).Padding(6, 4, 6, 4).ColBetween(0)
            .Clip()
            .Enter())
        {
            Origami.ScrollView(paper, "gv_stats_scroll", panelWidth - StatsPanelHorizontalPadding, scrollHeight)
                .Padding(0).SmoothScroll(false)
                .Body(() =>
                {
                    using (paper.Column("gv_stats_content")
                        .Width(UnitValue.Stretch()).Height(UnitValue.Auto).ColBetween(0)
                        .OnPostLayout(_statsContentLayoutCallback ??= CaptureStatsContentHeight)
                        .Enter())
                    {
                        using var foldoutStyle = Origami.PushFoldoutStyle(OrigamiFoldoutStyle.UnityInspector);
                        // Unity 7 Stats_Window.uss sets .unity-foldout__text to 13px bold and
                        // the stats panel rows to 12px text with 13px minimum height.
                        using (Origami.PushTheme(GetStatsFoldoutTheme(font)))
                        {
                            StatsFoldout(paper, "gv_stats_hardware", Loc.Get("gameview.stats.hardware"), defaultExpanded: true)
                                .Body(() => DrawHardwareSection(paper, font, fontSize, rowHeight));

                            StatsFoldout(paper, "gv_stats_scene", Loc.Get("gameview.stats.scene"), defaultExpanded: true)
                                .Body(() => DrawSceneSection(paper, font, stats, fontSize, rowHeight));

                            StatsFoldout(paper, "gv_stats_draws", Loc.Get("gameview.stats.draws"), defaultExpanded: false)
                                .Body(() => DrawDrawsSection(paper, font, stats, fontSize, rowHeight));

                            StatsFoldout(paper, "gv_stats_grd", Loc.Get("gameview.stats.grd"), defaultExpanded: false)
                                .Body(() => Row(paper, font, "gv_stats_grd_unavailable",
                                    Loc.Get("gameview.stats.unavailable.grd"), string.Empty, fontSize, rowHeight));

                            StatsFoldout(paper, "gv_stats_memory", Loc.Get("gameview.stats.memory"), defaultExpanded: false)
                                .Body(() => DrawMemorySection(paper, font, stats, fontSize, rowHeight));

                            StatsFoldout(paper, "gv_stats_animation_mesh", Loc.Get("gameview.stats.animation_mesh"), defaultExpanded: false)
                                .Body(() => Row(paper, font, "gv_stats_animation_mesh_unavailable",
                                    Loc.Get("gameview.stats.unavailable.animation_mesh"), string.Empty, fontSize, rowHeight));

                            StatsFoldout(paper, "gv_stats_xengine", Loc.Get("gameview.stats.xengine"), defaultExpanded: false)
                                .Body(() => DrawXEngineSection(paper, font, stats, fontSize, rowHeight));
                        }

                        using (paper.Row("gv_stats_profiler_row").Width(UnitValue.Stretch()).Height(28).Enter())
                        {
                            paper.Box("gv_stats_profiler_spacer").Width(UnitValue.Stretch()).IsNotInteractable();
                            Origami.Button(paper, "gv_stats_profiler", "Profiler", OpenProfilerPanel)
                                .Small().Outline().LeadingIcon(EditorIcons.ChartLine)
                                .Disabled(EditorApplication.Instance == null)
                                .Tooltip("Open the Profiler window")
                                .Show();
                        }
                    }
                });
        }
    }

    private void CaptureStatsContentHeight(ElementHandle _, Rect rect)
        => _statsContentHeight = MathF.Max(1f, (float)rect.Size.Y);

    private static FoldoutBuilder StatsFoldout(Paper paper, string id, string title, bool defaultExpanded)
        => Origami.Foldout(paper, id, title).Expanded(
            StatsFoldoutPreferences.GetExpanded(id, defaultExpanded),
            expanded => StatsFoldoutPreferences.SetExpanded(id, expanded));

    private OrigamiTheme GetStatsFoldoutTheme(FontFile font)
    {
        OrigamiTheme sourceTheme = EditorTheme.OrigamiTheme;
        FontFile boldFont = EditorTheme.FontBold ?? font;
        if (_statsFoldoutTheme == null
            || !ReferenceEquals(_statsFoldoutSourceTheme, sourceTheme)
            || !ReferenceEquals(_statsFoldoutBoldFont, boldFont))
        {
            OrigamiTheme statsTheme = sourceTheme.Clone();
            statsTheme.Font = boldFont;
            statsTheme.Metrics.FontSize = 13f;
            statsTheme.Metrics.FontSizeSmall = 12f;
            statsTheme.Metrics.HeaderHeight = 18f;
            _statsFoldoutTheme = statsTheme;
            _statsFoldoutSourceTheme = sourceTheme;
            _statsFoldoutBoldFont = boldFont;
        }

        return _statsFoldoutTheme;
    }

    private void DrawHardwareSection(Paper paper, FontFile font, float fontSize, float rowHeight)
    {
        string target = _rt is { } renderTarget
            ? $"{renderTarget.Width} x {renderTarget.Height}"
            : "—";
        Row(paper, font, "gv_stats_resolution", Loc.Get("game.resolution"), target, fontSize, rowHeight);

        var device = Graphics.Device;
        string backend = device?.Backend switch
        {
            GraphicsBackend.Vulkan => "Vulkan",
            GraphicsBackend.Direct3D12 => "Direct3D 12",
            GraphicsBackend.Direct3D11 => "Direct3D 11",
            _ => device?.Capabilities.BackendName ?? "No device",
        };
        Row(paper, font, "gv_stats_backend", Loc.Get("pref.graphics_backend"), backend, fontSize, rowHeight);

        string? adapter = device?.Capabilities.Baseline?.DeviceName;
        if (!string.IsNullOrWhiteSpace(adapter))
            Row(paper, font, "gv_stats_adapter", "GPU", adapter, fontSize, rowHeight, truncateRight: true);
    }

    private static void DrawSceneSection(Paper paper, FontFile font, RenderStats.Frame stats, float fontSize, float rowHeight)
    {
        Row(paper, font, "gv_stats_cameras", Loc.Get("overlay.cameras"), stats.Cameras.ToString(), fontSize, rowHeight);
        Row(paper, font, "gv_stats_lights", Loc.Get("gameview.lights"),
            $"D:{stats.DirectionalLights} P:{stats.PointLights} S:{stats.SpotLights}", fontSize, rowHeight,
            "Active lights this frame. D = Directional (sun), P = Point (omni), S = Spot. Each light adds a lighting pass over affected geometry.");
        int culledPercent = stats.RenderablesCollected > 0
            ? (int)(stats.RenderablesCulled * 100f / stats.RenderablesCollected) : 0;
        Row(paper, font, "gv_stats_culling", Loc.Get("gameview.culled"),
            $"{stats.RenderablesCulled}/{stats.RenderablesCollected} ({culledPercent}%)", fontSize, rowHeight,
            "Objects removed by frustum culling before rendering. Higher percentage means more objects are outside the camera view and skipped.");
    }

    private static void DrawDrawsSection(Paper paper, FontFile font, RenderStats.Frame stats, float fontSize, float rowHeight)
    {
        long colorTriangles = stats.Triangles - stats.ShadowTriangles;
        long colorVertices = stats.Vertices - stats.ShadowVertices;
        Row(paper, font, "gv_stats_draw_calls", Loc.Get("gameview.draws"),
            $"{stats.DrawCalls} ({stats.InstancedDrawCalls} inst)", fontSize, rowHeight,
            "Individual GPU draw commands issued this frame. Each draw sends geometry to the GPU. Instanced draws render multiple copies in a single call.");
        Row(paper, font, "gv_stats_batches", Loc.Get("gameview.batches"), stats.Batches.ToString(), fontSize, rowHeight,
            "Groups of draw calls sharing the same material and render state. Fewer batches means less CPU overhead from state changes between draws.");
        Row(paper, font, "gv_stats_tris_verts", Loc.Get("gameview.tris_verts"),
            $"{FormatCount(colorTriangles)} / {FormatCount(colorVertices)}", fontSize, rowHeight,
            "Total triangles and vertices submitted to the GPU for the color pass. High counts impact GPU fill rate and vertex processing.");
    }

    private static void DrawMemorySection(Paper paper, FontFile font, RenderStats.Frame stats, float fontSize, float rowHeight)
    {
        // RenderStats reports requested transient render-target bytes, not resident process or GPU memory.
        Row(paper, font, "gv_stats_transient_rt_bytes", Loc.Get("gameview.stats.transient_rt_bytes"),
            FormatBytes(stats.TransientRenderTargetBytes), fontSize, rowHeight);
        Row(paper, font, "gv_stats_transient_rt_count", Loc.Get("gameview.stats.transient_rt_requests"),
            stats.TransientRenderTargetCount.ToString(), fontSize, rowHeight);
        Row(paper, font, "gv_stats_memory_scope", Loc.Get("gameview.stats.unavailable.memory"),
            string.Empty, fontSize, rowHeight,
            "This is the requested transient render-target allocation total. It does not measure resident process or GPU memory.");
    }

    private static void DrawXEngineSection(Paper paper, FontFile font, RenderStats.Frame stats, float fontSize, float rowHeight)
    {
        float fps = stats.FrameTimeMs > 0 ? 1000f / stats.FrameTimeMs : 0;
        using (paper.Row("gv_st_fps").Height(16).Enter())
        {
            paper.Box("gv_st_fps_v").Text($"{fps:F0} FPS", font).TextColor(FpsColor(fps))
                .FontSize(fontSize + 3).Alignment(TextAlignment.MiddleLeft);
            paper.Box("gv_st_fps_ms").Text(FormatMs(stats.FrameTimeMs), font).TextColor(Dim)
                .FontSize(fontSize).Alignment(TextAlignment.MiddleRight);
        }

        paper.Box("gv_st_graph").Width(UnitValue.Stretch()).Height(50f).IsNotInteractable()
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, bounds) => DrawFrameTimeGraph(canvas, bounds, font)));

        Row(paper, font, "gv_quality", "Quality", stats.QualityTier.ToString(), fontSize, rowHeight);
        int atlasSize = stats.ShadowAtlasSize > 0 ? stats.ShadowAtlasSize : QualitySettings.ShadowAtlasSize;
        Row(paper, font, "gv_atlas", $"Atlas {atlasSize}px",
            $"{stats.ShadowAtlasClears} clear / {stats.ShadowPassesSkipped} skip", fontSize, rowHeight);
        Row(paper, font, "gv_fx_mode", "Image FX",
            stats.ImageEffectsEnabled ? "enabled" : $"preview skip ({stats.ImageEffectsSkipped})", fontSize, rowHeight);
        Row(paper, font, "gv_waited", Loc.Get("gameview.waited"), FormatMs(Graphics.LastFrameWaitMs), fontSize, rowHeight,
            "Time the main thread spent blocked at end of frame waiting for the render thread to finish executing this frame's command buffers. " +
            "High values mean the render thread is the bottleneck (GPU work or command-buffer execution dominates the frame). " +
            "Near-zero values mean the main thread (update + encoding) takes longer than rendering, so the render thread was already idle when we asked.");

        Section(paper, font, "gv_ht", Loc.Get("gameview.sec_target"), FormatMainThread(stats.ColorPassMs), fontSize);
        if (stats.ShadowPasses > 0 || stats.ShadowCasters > 0)
        {
            int shadowCulledPercent = stats.ShadowRenderablesCollected > 0
                ? (int)(stats.ShadowRenderablesCulled * 100f / stats.ShadowRenderablesCollected) : 0;
            Section(paper, font, "gv_hs", Loc.Get("gameview.sec_shadows"), FormatMainThread(stats.ShadowPassMs), fontSize);
            Row(paper, font, "gv_sdc", Loc.Get("gameview.draws"),
                $"{stats.ShadowDrawCalls} ({stats.ShadowInstancedDrawCalls} inst)", fontSize, rowHeight,
                "Draw calls for shadow map rendering. Each shadow-casting light renders the scene from its perspective to build depth maps.");
            Row(paper, font, "gv_spa", Loc.Get("gameview.passes"), stats.ShadowPasses.ToString(), fontSize, rowHeight,
                "Number of shadow map renders. Directional lights use cascaded shadow maps (multiple passes per light). Point lights use 6 passes (cube map).");
            Row(paper, font, "gv_str", Loc.Get("gameview.tris_verts"),
                $"{FormatCount(stats.ShadowTriangles)} / {FormatCount(stats.ShadowVertices)}", fontSize, rowHeight,
                "Geometry rendered into shadow maps. This is additional to the color pass geometry and can be a major cost with many shadow casters.");
            Row(paper, font, "gv_scu", Loc.Get("gameview.culled"),
                $"{stats.ShadowRenderablesCulled}/{stats.ShadowRenderablesCollected} ({shadowCulledPercent}%)", fontSize, rowHeight,
                "Objects culled from shadow-map rendering. Each shadow pass has its own frustum, so culling rates differ from the camera.");
            Row(paper, font, "gv_sca", Loc.Get("gameview.casters"), stats.ShadowCasters.ToString(), fontSize, rowHeight,
                "Lights with shadow mapping enabled. Each shadow caster adds one or more shadow passes to the frame.");
        }

        if (stats.ImageEffects > 0)
        {
            Section(paper, font, "gv_hf", Loc.Get("gameview.sec_postfx"), FormatMainThread(stats.PostFxMs), fontSize);
            Row(paper, font, "gv_fx", $"{stats.ImageEffects} effects", $"{stats.ImageEffectPasses} passes", fontSize, rowHeight,
                "Post-processing effects applied after rendering (bloom, tone mapping, SSAO, etc). Each effect may use multiple full-screen passes.");
        }
    }

    private static void OpenProfilerPanel()
    {
        EditorApplication.Instance?.OpenPanel(typeof(ProfilerPanel));
    }

    private static void Row(Paper paper, FontFile font, string id, string left, string right, float fontSize, float height,
        string? tooltip = null, bool truncateRight = false)
    {
        // Unity 7 .statsfield uses a 13px content minimum and 1px margins on all sides.
        using (paper.Row(id).Height(height).Margin(1f).Enter())
        {
            var label = paper.Box($"{id}_l").Text(left, font).TextColor(Dim).FontSize(fontSize).Alignment(TextAlignment.MiddleLeft);
            if (tooltip != null) label.Tooltip(tooltip);
            var value = paper.Box($"{id}_r");
            if (truncateRight) value.Width(UnitValue.Stretch()).Margin(0, 4, 0, 0);
            value.Text(right, font).TextColor(Val).FontSize(fontSize).Alignment(TextAlignment.MiddleRight);
            if (truncateRight) value.TextTruncate().Tooltip(right).IsNotInteractable();
        }
    }

    private static void Section(Paper paper, FontFile font, string id, string label, string timing, float fontSize)
    {
        paper.Box($"{id}_s").Height(2);
        using (paper.Row(id).Height(11).Enter())
        {
            paper.Box($"{id}_l").Text(label, font).TextColor(Hdr).FontSize(fontSize - 1).Alignment(TextAlignment.MiddleLeft);
            paper.Box($"{id}_t").Text(timing, font).TextColor(Dim).FontSize(fontSize - 1).Alignment(TextAlignment.MiddleRight);
        }
    }

    private static void DrawFrameTimeGraph(Quill.Canvas canvas, Rect bounds, FontFile? font)
    {
        float x = (float)bounds.Min.X, y = (float)bounds.Min.Y;
        float width = (float)bounds.Size.X, height = (float)bounds.Size.Y;
        float[] history = RenderStats.FrameTimeHistory;
        int head = RenderStats.FrameTimeIndex;
        int length = history.Length;

        canvas.RoundedRectFilled(x, y, width, height, 3, 3, 3, 3,
            Color32.FromArgb(255, 10, 10, 14));
        if (length == 0) return;

        float maxMs = 8f;
        for (int i = 0; i < length; i++)
            if (history[i] > maxMs) maxMs = history[i];
        maxMs = MathF.Ceiling(maxMs / 8f) * 8f;

        float gx = x + 1, gy = y + 1, graphWidth = width - 2, graphHeight = height - 2;
        DrawTargetLine(canvas, font, gx, gy, graphWidth, graphHeight, maxMs, 16.67f, "60",
            Color32.FromArgb(35, 80, 200, 100));
        DrawTargetLine(canvas, font, gx, gy, graphWidth, graphHeight, maxMs, 33.33f, "30",
            Color32.FromArgb(35, 220, 180, 50));

        float barWidth = graphWidth / length;
        for (int i = 0; i < length; i++)
        {
            float ms = history[(head + i) % length];
            if (ms <= 0) continue;
            float barHeight = MathF.Min((ms / maxMs) * graphHeight, graphHeight);
            Color32 color = ms < 16.67f ? Color32.FromArgb(200, 70, 190, 110)
                : ms < 33.33f ? Color32.FromArgb(200, 210, 170, 50)
                : Color32.FromArgb(200, 210, 55, 55);
            canvas.RectFilled(gx + i * barWidth, gy + graphHeight - barHeight, MathF.Max(1, barWidth - 0.5f), barHeight, color);
        }
    }

    private static void DrawTargetLine(Quill.Canvas canvas, FontFile? font,
        float gx, float gy, float width, float height, float maxMs, float targetMs, string label, Color32 color)
    {
        float lineY = gy + height - (targetMs / maxMs) * height;
        if (lineY <= gy || lineY >= gy + height) return;
        canvas.SetStrokeColor(color); canvas.SetStrokeWidth(0.5f);
        canvas.BeginPath(); canvas.MoveTo(gx, lineY); canvas.LineTo(gx + width, lineY); canvas.Stroke();
        if (font != null)
            canvas.DrawText(label, gx + 1, lineY - 8, color, 7, font, 0);
    }

    private static string FormatMs(float milliseconds) => $"{milliseconds,5:0.00}ms";
    private static string FormatMainThread(float milliseconds) => $"{Loc.Get("gameview.main_thread")} {milliseconds,5:0.00}ms";
    private static string FormatCount(long value) => value >= 1_000_000 ? $"{value / 1_000_000.0:F1}M"
        : value >= 1_000 ? $"{value / 1_000.0:F1}K" : value.ToString();
    private static string FormatBytes(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000.0:F1} GB"
        : bytes >= 1_000_000 ? $"{bytes / 1_000_000.0:F1} MB"
        : bytes >= 1_000 ? $"{bytes / 1_000.0:F1} KB" : $"{bytes} B";

    /// <summary>Unity GameView stores each Stats foldout in EditorPrefs across window recreation and editor restarts.</summary>
    internal static class StatsFoldoutPreferences
    {
        private sealed record Document(int Version, Dictionary<string, bool> Expanded);

        private static Dictionary<string, bool>? s_expanded;
        private static string? s_testFilePath;
        private static bool s_canWrite = true;

        internal static bool GetExpanded(string key, bool defaultExpanded)
        {
            EnsureLoaded();
            return s_expanded!.TryGetValue(key, out bool expanded) ? expanded : defaultExpanded;
        }

        internal static void SetExpanded(string key, bool expanded)
        {
            EnsureLoaded();
            s_expanded![key] = expanded;
            Save();
        }

        // Tests use a private temp path so they cannot read or modify a user's editor preferences.
        internal static void SetFilePathForTests(string path)
        {
            s_testFilePath = path;
            s_expanded = null;
            s_canWrite = true;
        }

        internal static void ResetForTests()
        {
            s_testFilePath = null;
            s_expanded = null;
            s_canWrite = true;
        }

        private static string? FilePath
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(s_testFilePath)) return s_testFilePath;
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrWhiteSpace(appData))
                    appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return string.IsNullOrWhiteSpace(appData)
                    ? null
                    : Path.Combine(appData, "XEngine", "GameViewStats.json");
            }
        }

        private static void EnsureLoaded()
        {
            if (s_expanded != null) return;

            s_expanded = new Dictionary<string, bool>(StringComparer.Ordinal);
            string? path = FilePath;
            if (path == null || !File.Exists(path)) return;

            try
            {
                if (new FileInfo(path).Length > 16 * 1024)
                    throw new InvalidDataException("Game View Stats preferences exceed 16 KiB.");

                Document? document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
                if (document is not { Version: 1, Expanded: not null } || document.Expanded.Count > 64)
                    throw new InvalidDataException("Unsupported Game View Stats preferences document.");

                var loaded = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach ((string key, bool expanded) in document.Expanded)
                {
                    if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
                        throw new InvalidDataException("Invalid Game View Stats foldout key.");
                    loaded[key] = expanded;
                }
                s_expanded = loaded;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Keep a corrupt/newer file intact. The editor uses current Unity-compatible defaults for this session.
                s_expanded.Clear();
                s_canWrite = false;
                XEngine.Runtime.Debug.LogWarning($"Cannot load Game View Stats preferences: {ex.Message}");
            }
        }

        private static void Save()
        {
            string? path = FilePath;
            if (!s_canWrite || path == null) return;

            string temp = path + ".tmp";
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(temp, JsonSerializer.Serialize(new Document(1, s_expanded!), new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                s_canWrite = false;
                XEngine.Runtime.Debug.LogWarning($"Cannot save Game View Stats preferences: {ex.Message}");
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static Color Dim => EditorTheme.Ink300;
    private static Color Val => EditorTheme.Ink500;
    private static Color Hdr => EditorTheme.Purple400;
    private static Color FpsColor(float fps) => fps >= 55 ? EditorTheme.Green400 : fps >= 28 ? EditorTheme.Amber400 : EditorTheme.Red400;
}
