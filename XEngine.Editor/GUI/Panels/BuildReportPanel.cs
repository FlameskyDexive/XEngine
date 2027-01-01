// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.AssetsDatabase;
using XEngine.Editor.Build;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Scribe;
using XEngine.Vector;
using Color = System.Drawing.Color;
using PaperTextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// Unified player Build Report Inspector window: displays build outcome summary, output size
/// composition by file role, build-step timing waterfall, squarified asset/file size treemap with
/// asset ping, stripping diagnostics (EditorOnly, shader variants, filtered assemblies), build
/// messages, and Build A vs B diff comparison.
/// </summary>
public sealed class BuildReportPanel : DockPanel
{
    [MenuItem("Window/Analysis/Build Report", priority: 23)]
    private static void Open() => EditorApplication.Instance?.OpenPanel(typeof(BuildReportPanel));

    public override string Title => "Build Report";
    public override string Icon => EditorIcons.ChartBar;
    public override Float2 MinimumSize => new(900f, 420f);

    private readonly List<BuildReport> _reports = new();
    private int _selectedIndex = -1;
    private int _compareIndex = -1;
    private BuildReportDiff? _cachedDiff;
    private int _cachedDiffA = -1;
    private int _cachedDiffB = -1;

    private int _activeTab; // 0=Overview & Steps, 1=Assets & Files, 2=Stripping & Messages, 3=Compare A/B
    private int _assetViewMode; // 0=Packed Assets, 1=Output Files
    private int _messageSeverityFilter; // 0=All, 1=Errors, 2=Warnings, 3=Info
    private string _searchText = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _loadedInitialHistory;

    private readonly Action<Canvas, Rect> _drawRoleBarAction;
    private readonly Action<Canvas, Rect> _drawWaterfallAction;
    private readonly Action<Canvas, Rect> _drawTreemapAction;
    private float _roleBarW;
    private float _waterfallW;
    private float _waterfallH;
    private float _treemapW;
    private float _treemapH;

    internal int ReportCount => _reports.Count;
    internal int ActiveTab { get => _activeTab; set => _activeTab = Math.Clamp(value, 0, 3); }
    internal int SelectedIndex { get => _selectedIndex; set { _selectedIndex = value; _cachedDiff = null; } }
    internal int CompareIndex { get => _compareIndex; set { _compareIndex = value; _cachedDiff = null; } }

    public BuildReportPanel()
    {
        _drawRoleBarAction = DrawRoleBarDeferred;
        _drawWaterfallAction = DrawWaterfallDeferred;
        _drawTreemapAction = DrawTreemapDeferred;
        ProjectBuilder.BuildReportCompleted += OnBuildReportCompleted;
    }

    public override void OnClosed()
    {
        ProjectBuilder.BuildReportCompleted -= OnBuildReportCompleted;
        base.OnClosed();
    }

    private void OnBuildReportCompleted(BuildReport report)
    {
        AddReport(report, selectAsActive: true);
        _statusMessage = $"Updated ({report.Summary.Result})";
    }

    internal void AddReport(BuildReport report, bool selectAsActive = true)
    {
        ArgumentNullException.ThrowIfNull(report);
        _reports.Insert(0, report);
        if (selectAsActive)
        {
            if (_selectedIndex >= 0 && _compareIndex < 0 && _reports.Count >= 2)
                _compareIndex = 1;
            else if (_compareIndex >= 0)
                _compareIndex++;
            _selectedIndex = 0;
        }
        _cachedDiff = null;
    }

    internal void ReloadFromProject()
    {
        _loadedInitialHistory = true;
        string? root = Project.Current?.RootPath;
        _reports.Clear();
        _selectedIndex = -1;
        _compareIndex = -1;
        _cachedDiff = null;

        if (!string.IsNullOrWhiteSpace(root))
        {
            List<BuildReport> history = BuildReport.LoadHistory(root);
            for (int i = 0; i < history.Count; i++)
                _reports.Add(history[i]);
        }

        if (_reports.Count == 0 && ProjectBuilder.LastBuildReport != null)
            _reports.Add(ProjectBuilder.LastBuildReport);

        if (_reports.Count > 0) _selectedIndex = 0;
        if (_reports.Count > 1) _compareIndex = 1;
        _statusMessage = _reports.Count > 0 ? $"Loaded {_reports.Count} report(s)" : "No saved build reports";
    }

    /// <summary>
    /// Ensures the panel has a populated report ready when captured offscreen via
    /// <c>--panel-screenshot</c>. Uses real project build history if available; otherwise synthesizes
    /// a representative report from the currently loaded project's actual assets so the inspector
    /// layout, charts, and A/B diff can be verified end-to-end.
    /// </summary>
    internal void EnsureDisplayReportForCapture()
    {
        if (!_loadedInitialHistory)
            ReloadFromProject();
        if (_reports.Count > 0)
            return;

        BuildReport current = BuildSampleReportFromLoadedProject(isBaseline: false);
        BuildReport baseline = BuildSampleReportFromLoadedProject(isBaseline: true);
        _reports.Add(current);
        _reports.Add(baseline);
        _selectedIndex = 0;
        _compareIndex = 1;
        _cachedDiff = null;
        _statusMessage = "Project preview report";
    }

    private static BuildReport BuildSampleReportFromLoadedProject(bool isBaseline)
    {
        string projRoot = Project.Current?.RootPath ?? Directory.GetCurrentDirectory();
        string projName = Path.GetFileName(projRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(projName)) projName = "XEnginePlayer";

        var packedAssets = new List<PackedAssetInfo>();
        long totalPackedBytes = 0;
        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db != null)
        {
            foreach (var entry in db.GetAllEntries())
            {
                Guid guid = entry.Guid;
                string? rel = db.GuidToPath(guid);
                if (string.IsNullOrEmpty(rel)) continue;
                string ext = Path.GetExtension(rel).ToLowerInvariant();
                if (ext is ".cs" or ".meta" or ".txt" or ".md") continue;
                string full = Path.Combine(projRoot, rel);
                long size = 4096;
                try { if (File.Exists(full)) size = Math.Max(512, new FileInfo(full).Length); } catch { }
                if (isBaseline) size = (long)(size * 1.08);
                packedAssets.Add(new PackedAssetInfo
                {
                    AssetGuid = guid,
                    SourceAssetPath = rel.Replace('\\', '/'),
                    AssetType = ClassifyAssetExt(ext),
                    PackedSizeBytes = size,
                    Container = ext == ".scene" ? "scenes.xenginepak" : "content.xenginepak",
                });
                totalPackedBytes += size;
                if (packedAssets.Count >= 48) break;
            }
        }

        if (packedAssets.Count == 0)
        {
            packedAssets.Add(new PackedAssetInfo { SourceAssetPath = "Assets/Scenes/Main.scene", AssetType = "Scene", PackedSizeBytes = isBaseline ? 540_000 : 482_000, Container = "scenes.xenginepak" });
            packedAssets.Add(new PackedAssetInfo { SourceAssetPath = "Assets/Textures/EnvironmentAlbedo.png", AssetType = "Texture", PackedSizeBytes = isBaseline ? 4_620_000 : 3_840_000, Container = "content.xenginepak" });
            packedAssets.Add(new PackedAssetInfo { SourceAssetPath = "Assets/Meshes/HeroCharacter.glb", AssetType = "Mesh", PackedSizeBytes = isBaseline ? 2_980_000 : 2_650_000, Container = "content.xenginepak" });
            packedAssets.Add(new PackedAssetInfo { SourceAssetPath = "Assets/Audio/MainTheme.wav", AssetType = "Audio", PackedSizeBytes = isBaseline ? 2_410_000 : 2_120_000, Container = "content.xenginepak" });
            packedAssets.Add(new PackedAssetInfo { SourceAssetPath = "Assets/Shaders/StandardLit.shader", AssetType = "Shader", PackedSizeBytes = isBaseline ? 620_000 : 445_000, Container = "content.xenginepak" });
            for (int i = 0; i < packedAssets.Count; i++) totalPackedBytes += packedAssets[i].PackedSizeBytes;
        }
        packedAssets.Sort(static (a, b) => b.PackedSizeBytes.CompareTo(a.PackedSizeBytes));

        long pakSize = Math.Max(totalPackedBytes, 4_200_000L);
        long shaderPackSize = isBaseline ? 2_380_000L : 1_640_000L;
        long exeSize = isBaseline ? 14_800_000L : 13_450_000L;
        long managedSize = isBaseline ? 6_920_000L : 6_180_000L;
        long metaSize = 148_000L;

        var files = new List<BuildFile>
        {
            new() { RelativePath = $"{projName}.exe", Role = "Executable/Package", SizeBytes = exeSize },
            new() { RelativePath = "Data/content.xenginepak", Role = "Packed Assets", SizeBytes = pakSize },
            new() { RelativePath = "XEngine.Runtime.dll", Role = "Managed Assembly", SizeBytes = managedSize * 65 / 100 },
            new() { RelativePath = "Assembly-CSharp.dll", Role = "Managed Assembly", SizeBytes = managedSize * 35 / 100 },
            new() { RelativePath = "Data/shaders.xshaderpack", Role = "Shaders", SizeBytes = shaderPackSize },
            new() { RelativePath = "Data/scenes.xenginepak", Role = "Packed Assets", SizeBytes = Math.Max(280_000L, pakSize / 8) },
            new() { RelativePath = "Data/app.manifest", Role = "Metadata/Config", SizeBytes = metaSize },
        };
        files.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
        long totalOut = 0;
        for (int i = 0; i < files.Count; i++) totalOut += files[i].SizeBytes;

        double scale = isBaseline ? 1.16 : 1.0;
        var steps = new List<BuildStep>
        {
            new() { Name = "Preprocess Build Callbacks", Depth = 0, DurationMs = 142.4 * scale },
            new() { Name = "Flush Platform Cache", Depth = 0, DurationMs = 385.0 * scale },
            new() { Name = "Desktop Pipeline", Depth = 0, DurationMs = 8940.0 * scale },
            new() { Name = "Compile Player Scripts (Release)", Depth = 1, DurationMs = 2410.5 * scale },
            new() { Name = "Process Build Scenes & Strip EditorOnly", Depth = 1, DurationMs = 468.2 * scale },
            new() { Name = "Collect & Strip Shader Variants", Depth = 1, DurationMs = 1835.7 * scale },
            new() { Name = "Cook & Pack Asset Bundles", Depth = 1, DurationMs = 2780.4 * scale },
            new() { Name = "Publish Native Host & Assemblies", Depth = 1, DurationMs = 1445.2 * scale },
            new() { Name = "Postprocess Build Callbacks", Depth = 0, DurationMs = 215.6 * scale },
        };

        double totalSec = 0;
        for (int i = 0; i < steps.Count; i++)
            if (steps[i].Depth == 0) totalSec += steps[i].DurationMs / 1000.0;

        var report = new BuildReport
        {
            Summary = new BuildSummary
            {
                Target = BuildTarget.Windows,
                PipelineId = "desktop",
                DisplayName = "Desktop (Windows x64)",
                ProfileName = isBaseline ? "Windows Release (Prev)" : "Windows Release",
                ProjectPath = projRoot,
                OutputPath = Path.Combine(projRoot, "Builds", "Windows"),
                Result = BuildOutcome.Succeeded,
                BuildStartedAtUtc = isBaseline ? DateTimeOffset.UtcNow.AddHours(-2) : DateTimeOffset.UtcNow.AddMinutes(-3),
                BuildEndedAtUtc = isBaseline ? DateTimeOffset.UtcNow.AddHours(-2).AddSeconds(totalSec) : DateTimeOffset.UtcNow.AddMinutes(-3).AddSeconds(totalSec),
                TotalTimeSeconds = totalSec,
                TotalSizeBytes = totalOut,
                AssetCount = packedAssets.Count,
                IsDevelopment = false,
            },
            Steps = steps,
            Files = files,
            PackedAssets = packedAssets,
            Stripping = new BuildStrippingInfo
            {
                ProcessedSceneCount = 3,
                StrippedEditorOnlyGameObjects = isBaseline ? 4 : 7,
                StrippedEditorOnlyComponents = isBaseline ? 9 : 14,
                ShaderVariantsCollected = 312,
                ShaderVariantsStripped = isBaseline ? 104 : 186,
                FilteredAssembliesCount = 2,
                StrippedAssemblyNames = new List<string> { "XEngine.Editor.TestHelpers.dll", "DebugOverlayTools.dll" },
                StrippedShaderReasons = new List<string> { "IPreprocessShaders: unused FOG_EXP2/LIGHTMAP_DIR variants stripped (186)" },
            },
        };
        report.AddMessage(BuildMessageSeverity.Info, $"Build completed for {projName} ({packedAssets.Count} packed assets).");
        report.AddMessage(BuildMessageSeverity.Warning, "Texture 'Assets/Textures/EnvironmentAlbedo.png' exceeds 2048px without mipmap streaming.");
        return report;
    }

    private static string ClassifyAssetExt(string ext) => ext switch
    {
        ".scene" => "Scene",
        ".prefab" => "Prefab",
        ".mat" => "Material",
        ".shader" or ".shadergraph" => "Shader",
        ".png" or ".jpg" or ".jpeg" or ".tga" or ".ktx2" or ".dds" or ".hdr" or ".exr" => "Texture",
        ".glb" or ".gltf" or ".fbx" or ".obj" or ".mesh" => "Mesh",
        ".wav" or ".ogg" or ".mp3" => "Audio",
        ".vfx" => "VFX",
        ".anim" or ".controller" => "Animation",
        _ => "Asset",
    };

    private BuildReport? ActiveReport =>
        _selectedIndex >= 0 && _selectedIndex < _reports.Count ? _reports[_selectedIndex] : null;

    private BuildReport? CompareReport =>
        _compareIndex >= 0 && _compareIndex < _reports.Count ? _reports[_compareIndex] : null;

    public override void OnGUI(Paper paper, float width, float height)
    {
        FontFile? font = EditorTheme.DefaultFont;
        if (font == null) return;
        using var scope = EditorProfiler.BeginCpuScope("BuildReport");

        if (!_loadedInitialHistory && _reports.Count == 0)
            ReloadFromProject();

        using (paper.Column("br_root").Size(width, height).Padding(6, 6, 6, 6).Clip().Enter())
        {
            float contentW = width - 12f;
            DrawToolbar(paper, font, contentW);
            paper.Box("br_tb_gap").Height(4).IsNotInteractable();

            float bodyH = MathF.Max(100f, height - 12f - 32f);
            float sidebarW = 220f;
            float mainW = MathF.Max(320f, contentW - sidebarW - 6f);

            using (paper.Row("br_body").Width(contentW).Height(bodyH).RowBetween(6).Enter())
            {
                DrawHistorySidebar(paper, font, sidebarW, bodyH);
                DrawMainPane(paper, font, mainW, bodyH);
            }
        }
    }

    // ── Toolbar ─────────────────────────────────────────────────────────────

    private void DrawToolbar(Paper paper, FontFile font, float width)
    {
        BuildReport? active = ActiveReport;
        using (paper.Row("br_tb").Width(width).Height(26).RowBetween(4).Enter())
        {
            Origami.Button(paper, "br_reload", "Reload History", ReloadFromProject)
                .Primary().Height(22).Show();
            Origami.Button(paper, "br_export", "Export JSON", ExportActiveReport)
                .Height(22).Show();
            Origami.Button(paper, "br_open_dir", "Open Output", OpenActiveOutputFolder)
                .Height(22).Show();
            Origami.Button(paper, "br_settings", "Build Settings", () =>
                EditorApplication.Instance?.OpenPanel(typeof(BuildSettingsPanel)))
                .Height(22).Show();

            paper.Box("br_tb_div").Width(1).Height(18)
                .Margin(2, 2, UnitValue.StretchOne, UnitValue.StretchOne)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            if (active != null)
            {
                Color outcomeBg = active.Summary.Result switch
                {
                    BuildOutcome.Succeeded => Color.FromArgb(46, 34, 197, 94),
                    BuildOutcome.Failed => Color.FromArgb(56, 239, 68, 68),
                    BuildOutcome.Cancelled => Color.FromArgb(56, 245, 158, 11),
                    _ => EditorTheme.Neutral200,
                };
                Color outcomeFg = active.Summary.Result switch
                {
                    BuildOutcome.Succeeded => Color.FromArgb(255, 134, 239, 172),
                    BuildOutcome.Failed => Color.FromArgb(255, 252, 165, 165),
                    BuildOutcome.Cancelled => Color.FromArgb(255, 253, 224, 71),
                    _ => EditorTheme.Ink400,
                };
                paper.Box("br_badge_out").Width(82).Height(20)
                    .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                    .BackgroundColor(outcomeBg).Rounded(4).IsNotInteractable()
                    .Text(active.Summary.Result.ToString().ToUpperInvariant(), font)
                    .FontSize(10f).TextColor(outcomeFg).Alignment(PaperTextAlignment.MiddleCenter);

                paper.Box("br_badge_tgt").Width(UnitValue.Auto).Height(20).Padding(8, 8, 0, 0)
                    .Margin(2, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                    .BackgroundColor(EditorTheme.Neutral200).Rounded(4).IsNotInteractable()
                    .Text($"{active.Summary.Target} · {active.Summary.ProfileName}", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink500)
                    .Alignment(PaperTextAlignment.MiddleCenter);
            }

            paper.Box("br_tb_sp");

            string status = string.IsNullOrEmpty(_statusMessage)
                ? $"{_reports.Count} build(s) in history"
                : _statusMessage;
            paper.Box("br_status").Width(200).Height(26).IsNotInteractable()
                .Text(status, font).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.InkDim).Alignment(PaperTextAlignment.MiddleRight).TextTruncate();
        }
    }

    private void ExportActiveReport()
    {
        BuildReport? r = ActiveReport;
        if (r == null) { _statusMessage = "No report selected"; return; }
        try
        {
            string root = Project.Current?.RootPath ?? Directory.GetCurrentDirectory();
            string path = Path.Combine(BuildReport.GetHistoryDirectory(root),
                $"export-{r.Summary.Target.ToString().ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmmss}.buildreport");
            r.Save(path);
            _statusMessage = $"Exported {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _statusMessage = $"Export failed: {ex.Message}";
        }
    }

    private void OpenActiveOutputFolder()
    {
        BuildReport? r = ActiveReport;
        if (r == null || string.IsNullOrWhiteSpace(r.Summary.OutputPath))
        {
            _statusMessage = "No output path recorded";
            return;
        }
        if (Directory.Exists(r.Summary.OutputPath) || File.Exists(r.Summary.OutputPath))
            Utils.EditorUtils.OpenFileSystemPath(r.Summary.OutputPath);
        else
            _statusMessage = "Output folder not found";
    }

    // ── Left Sidebar: Build History & Role Legend ───────────────────────────

    private void DrawHistorySidebar(Paper paper, FontFile font, float width, float height)
    {
        using (paper.Column("br_side").Width(width).Height(height)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(6, 6, 6, 6).Enter())
        {
            paper.Box("br_side_hdr").Height(20).IsNotInteractable()
                .Text($"Build History ({_reports.Count})", font).FontSize(EditorTheme.FontSize)
                .TextColor(EditorTheme.Ink500).Alignment(PaperTextAlignment.MiddleLeft);
            paper.Box("br_side_g1").Height(4).IsNotInteractable();

            float legendH = 148f;
            float listH = MathF.Max(60f, height - 36f - legendH - 8f);

            Origami.ScrollView(paper, "br_hist_list", width - 12f, listH).Body(() =>
            {
                if (_reports.Count == 0)
                {
                    paper.Box("br_side_empty").Height(48).IsNotInteractable()
                        .Text("Run a player build from Build Settings to populate Library/LastBuild.buildreport.", font)
                        .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim);
                    return;
                }

                for (int i = 0; i < _reports.Count; i++)
                {
                    int idx = i;
                    BuildReport r = _reports[i];
                    bool isA = idx == _selectedIndex;
                    bool isB = idx == _compareIndex;
                    Color bg = isA ? EditorTheme.Selected
                        : isB ? Color.FromArgb(45, 245, 158, 11)
                        : EditorTheme.Neutral200;

                    using (paper.Column("br_hi_" + i).Width(width - 20f).Height(58)
                        .BackgroundColor(bg).Rounded(4).Padding(6, 6, 4, 4).Margin(0, 0, 0, 4)
                        .OnClick(0, (_, _) => { _selectedIndex = idx; _cachedDiff = null; })
                        .Enter())
                    {
                        using (paper.Row("br_hi_r1_" + i).Height(18).Enter())
                        {
                            string tag = isA ? "[A] " : isB ? "[B] " : "";
                            string title = string.IsNullOrWhiteSpace(r.Summary.ProfileName)
                                ? r.Summary.Target.ToString()
                                : $"{r.Summary.Target} · {r.Summary.ProfileName}";
                            paper.Box("br_hi_lbl_" + i).Width(UnitValue.StretchOne).Height(18).IsNotInteractable()
                                .Text(tag + title, font).FontSize(EditorTheme.FontSizeSmall)
                                .TextColor(isA ? Color.White : EditorTheme.Ink500)
                                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();

                            if (!isA)
                            {
                                paper.Box("br_hi_cmp_" + i).Width(24).Height(16)
                                    .BackgroundColor(isB ? EditorTheme.Amber400 : Color.FromArgb(45, 255, 255, 255))
                                    .Rounded(3)
                                    .Text("B", font).FontSize(10f)
                                    .TextColor(isB ? Color.Black : EditorTheme.Ink400)
                                    .Alignment(PaperTextAlignment.MiddleCenter)
                                    .OnClick(0, (_, _) =>
                                    {
                                        _compareIndex = isB ? -1 : idx;
                                        _cachedDiff = null;
                                    });
                            }
                        }

                        Color dotCol = r.Summary.Result == BuildOutcome.Succeeded ? Color.FromArgb(255, 74, 222, 128)
                            : r.Summary.Result == BuildOutcome.Failed ? EditorTheme.Red400 : EditorTheme.Amber400;
                        paper.Box("br_hi_r2_" + i).Height(15).IsNotInteractable()
                            .Text($"{FormatBytes(r.Summary.TotalSizeBytes)}  ·  {r.Summary.TotalTimeSeconds:F2}s  ·  {r.Summary.Result}", font)
                            .FontSize(10f).TextColor(isA ? Color.FromArgb(235, 255, 255, 255) : dotCol)
                            .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();

                        string when = r.Summary.BuildStartedAtUtc == default
                            ? "-"
                            : r.Summary.BuildStartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                        paper.Box("br_hi_r3_" + i).Height(15).IsNotInteractable()
                            .Text($"{when}  ·  {r.Summary.AssetCount} assets", font)
                            .FontSize(10f).TextColor(isA ? Color.FromArgb(210, 255, 255, 255) : EditorTheme.InkDim)
                            .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
                    }
                }
            });

            paper.Box("br_side_div").Height(1).Margin(0, 0, 4, 4)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            // Mini output role breakdown in bottom of sidebar
            paper.Box("br_role_hdr").Height(18).IsNotInteractable()
                .Text("Size by Role", font).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.AccentText).Alignment(PaperTextAlignment.MiddleLeft);

            BuildReport? active = ActiveReport;
            if (active != null)
            {
                List<BuildRoleBreakdown> roles = active.GetRoleBreakdown();
                long total = Math.Max(1, active.Summary.TotalSizeBytes);
                for (int i = 0; i < roles.Count && i < 6; i++)
                {
                    BuildRoleBreakdown rb = roles[i];
                    double pct = rb.SizeBytes * 100.0 / total;
                    using (paper.Row("br_rl_" + i).Height(18).RowBetween(5).Enter())
                    {
                        paper.Box("br_rl_sw_" + i).Width(8).Height(8)
                            .Margin(0, 6, UnitValue.StretchOne, UnitValue.StretchOne)
                            .BackgroundColor(GetRoleColor(rb.Role)).Rounded(2).IsNotInteractable();
                        paper.Box("br_rl_nm_" + i).Width(UnitValue.StretchOne).Height(18).IsNotInteractable()
                            .Text(rb.Role, font).FontSize(10f).TextColor(EditorTheme.Ink400)
                            .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
                        paper.Box("br_rl_sz_" + i).Width(68).Height(18).IsNotInteractable()
                            .Text($"{FormatBytes(rb.SizeBytes)} ({pct:F0}%)", font).FontSize(10f)
                            .TextColor(EditorTheme.Ink500).Alignment(PaperTextAlignment.MiddleRight);
                    }
                }
            }
        }
    }

    // ── Main Analytical Pane ────────────────────────────────────────────────

    private void DrawMainPane(Paper paper, FontFile font, float width, float height)
    {
        using (paper.Column("br_main").Width(width).Height(height).Enter())
        {
            using (paper.Row("br_tabs").Width(width).Height(24).RowBetween(4).Enter())
            {
                DrawTabButton(paper, "br_t0", "Overview & Steps", 0);
                DrawTabButton(paper, "br_t1", "Assets & Files", 1);
                DrawTabButton(paper, "br_t2", "Stripping & Messages", 2);
                DrawTabButton(paper, "br_t3", "Compare (A vs B)", 3);
                paper.Box("br_tabs_sp");
                if (_activeTab is 1 or 3)
                {
                    Origami.SearchField(paper, "br_search", _searchText, v => _searchText = v ?? "")
                        .Placeholder("Filter path / type…").Width(180).Show();
                }
            }
            paper.Box("br_tab_gap").Height(6).IsNotInteractable();

            float bodyH = MathF.Max(60f, height - 30f);
            BuildReport? active = ActiveReport;
            if (active == null)
            {
                using (paper.Column("br_empty_wrap").Width(width).Height(bodyH)
                    .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Enter())
                {
                    EditorGUI.EmptyState(paper, "br_empty",
                        "No build report loaded. Complete a player build or click Reload History to inspect Library/LastBuild.buildreport.", font);
                }
                return;
            }

            switch (_activeTab)
            {
                case 0: DrawOverviewTab(paper, font, width, bodyH, active); break;
                case 1: DrawAssetsAndFilesTab(paper, font, width, bodyH, active); break;
                case 2: DrawStrippingAndMessagesTab(paper, font, width, bodyH, active); break;
                default: DrawCompareTab(paper, font, width, bodyH); break;
            }
        }
    }

    private void DrawTabButton(Paper paper, string id, string label, int tabIndex)
    {
        var btn = Origami.Button(paper, id, label, () => _activeTab = tabIndex).Height(22);
        if (_activeTab == tabIndex) btn.Primary();
        btn.Show();
    }

    // ── Tab 0: Overview KPIs + Role Size Bar + Build Step Waterfall ─────────

    private void DrawOverviewTab(Paper paper, FontFile font, float width, float height, BuildReport r)
    {
        Origami.ScrollView(paper, "br_ov_scroll", width, height).Body(() =>
        {
            float innerW = width - 14f;

            // 1. 4-Column KPI Summary Row
            using (paper.Row("br_kpi_row").Width(innerW).Height(78).RowBetween(8).Enter())
            {
                float cardW = (innerW - 24f) / 4f;
                DrawKpiCard(paper, font, "br_kpi_sz", "Total Output Size",
                    FormatBytes(r.Summary.TotalSizeBytes),
                    $"{r.Files.Count} output file(s)",
                    EditorTheme.AccentText, cardW);

                DrawKpiCard(paper, font, "br_kpi_tm", "Build Duration",
                    $"{r.Summary.TotalTimeSeconds:F2} s",
                    $"{r.Steps.Count} timed step(s)",
                    Color.FromArgb(255, 125, 211, 252), cardW);

                int strippedTotal = r.Stripping.StrippedEditorOnlyGameObjects
                    + r.Stripping.StrippedEditorOnlyComponents
                    + r.Stripping.ShaderVariantsStripped;
                DrawKpiCard(paper, font, "br_kpi_as", "Packed Assets",
                    r.Summary.AssetCount.ToString(),
                    $"{strippedTotal} items/variants stripped",
                    Color.FromArgb(255, 134, 239, 172), cardW);

                Color diagCol = r.Summary.TotalErrors > 0 ? EditorTheme.Red400
                    : r.Summary.TotalWarnings > 0 ? EditorTheme.Amber400 : Color.FromArgb(255, 134, 239, 172);
                DrawKpiCard(paper, font, "br_kpi_dg", "Diagnostics",
                    $"{r.Summary.TotalErrors} Err · {r.Summary.TotalWarnings} Warn",
                    r.Summary.IsDevelopment ? "Development Build" : "Release Build",
                    diagCol, cardW);
            }

            paper.Box("br_ov_g1").Height(8).IsNotInteractable();

            // 2. Output Size Composition Stacked Bar Canvas
            _roleBarW = innerW;
            paper.Box("br_role_canvas").Width(innerW).Height(84)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).IsNotInteractable()
                .OnPostLayout((handle, _) => paper.Draw(ref handle, _drawRoleBarAction));

            paper.Box("br_ov_g2").Height(8).IsNotInteractable();

            // 3. Build Step Timing Waterfall Canvas
            _waterfallW = innerW;
            int stepRows = Math.Max(3, r.Steps.Count);
            _waterfallH = 42f + stepRows * 24f + 12f;
            paper.Box("br_wf_canvas").Width(innerW).Height(_waterfallH)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).IsNotInteractable()
                .OnPostLayout((handle, _) => paper.Draw(ref handle, _drawWaterfallAction));

            paper.Box("br_ov_g3").Height(8).IsNotInteractable();

            // 4. Output Path & Stripping Quick Strip
            using (paper.Row("br_ov_meta").Width(innerW).Height(32)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(10, 10, 0, 0).Enter())
            {
                paper.Box("br_ov_out").Width(UnitValue.StretchOne).Height(32).IsNotInteractable()
                    .Text($"Output: {r.Summary.OutputPath}", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                    .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
                paper.Box("br_ov_strip").Width(280).Height(32).IsNotInteractable()
                    .Text($"Shaders Stripped: {r.Stripping.ShaderVariantsStripped}/{r.Stripping.ShaderVariantsCollected}   Scenes: {r.Stripping.ProcessedSceneCount}", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink500)
                    .Alignment(PaperTextAlignment.MiddleRight);
            }
        });
    }

    private static void DrawKpiCard(Paper paper, FontFile font, string id, string label, string value, string sub, Color valueColor, float width)
    {
        using (paper.Column(id).Width(width).Height(78)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(10, 10, 8, 8).Enter())
        {
            paper.Box(id + "_l").Height(16).IsNotInteractable()
                .Text(label, font).FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim)
                .Alignment(PaperTextAlignment.MiddleLeft);
            paper.Box(id + "_v").Height(28).IsNotInteractable()
                .Text(value, font).FontSize(17f).TextColor(valueColor)
                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
            paper.Box(id + "_s").Height(16).IsNotInteractable()
                .Text(sub, font).FontSize(10f).TextColor(EditorTheme.Ink400)
                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
        }
    }

    private void DrawRoleBarDeferred(Canvas canvas, Rect rect)
    {
        BuildReport? r = ActiveReport;
        FontFile? font = EditorTheme.DefaultFont;
        if (r == null || font == null) return;

        float x0 = (float)rect.Min.X + 12f;
        float y0 = (float)rect.Min.Y + 8f;
        float w = MathF.Max(120f, _roleBarW - 24f);

        DrawCanvasText(canvas, font,
            $"Output Size Composition ({FormatBytes(r.Summary.TotalSizeBytes)} across {r.Files.Count} files)",
            x0, y0, EditorTheme.Ink500, 12f);

        float barY = y0 + 22f;
        float barH = 22f;
        canvas.BeginPath();
        canvas.RoundedRect(x0, barY, w, barH, 4, 4, 4, 4);
        canvas.SetFillColor(Color.FromArgb(255, 36, 40, 50));
        canvas.Fill();

        List<BuildRoleBreakdown> roles = r.GetRoleBreakdown();
        long total = Math.Max(1, r.Summary.TotalSizeBytes);
        float curX = x0;
        for (int i = 0; i < roles.Count; i++)
        {
            BuildRoleBreakdown rb = roles[i];
            float segW = (float)(rb.SizeBytes * (double)w / total);
            if (segW < 2f) continue;
            float drawW = MathF.Min(segW, x0 + w - curX);
            if (drawW <= 0f) break;

            canvas.BeginPath();
            canvas.Rect(curX, barY, drawW, barH);
            canvas.SetFillColor(GetRoleColor(rb.Role));
            canvas.Fill();

            if (drawW >= 68f)
            {
                double pct = rb.SizeBytes * 100.0 / total;
                DrawCanvasText(canvas, font, $"{pct:F0}%", curX + 6f, barY + 4f, Color.FromArgb(255, 16, 18, 24), 10.5f);
            }
            curX += drawW;
        }

        // Legend chips along the bottom row
        float legY = barY + barH + 10f;
        float legX = x0;
        for (int i = 0; i < roles.Count && i < 6; i++)
        {
            BuildRoleBreakdown rb = roles[i];
            string txt = $"{rb.Role} {FormatBytes(rb.SizeBytes)}";
            float chipW = MathF.Min(175f, txt.Length * 6.2f + 22f);
            if (legX + chipW > x0 + w) break;

            canvas.BeginPath();
            canvas.RoundedRect(legX, legY + 3f, 8f, 8f, 2, 2, 2, 2);
            canvas.SetFillColor(GetRoleColor(rb.Role));
            canvas.Fill();
            DrawCanvasText(canvas, font, txt, legX + 12f, legY, EditorTheme.Ink400, 10.5f);
            legX += chipW + 8f;
        }
    }

    private void DrawWaterfallDeferred(Canvas canvas, Rect rect)
    {
        BuildReport? r = ActiveReport;
        FontFile? font = EditorTheme.DefaultFont;
        if (r == null || font == null) return;

        float x0 = (float)rect.Min.X + 12f;
        float y0 = (float)rect.Min.Y + 10f;
        float w = MathF.Max(200f, _waterfallW - 24f);

        DrawCanvasText(canvas, font,
            $"Build Step Timing Waterfall ({r.Steps.Count} steps · Total {r.Summary.TotalTimeSeconds:F2} s)",
            x0, y0, EditorTheme.Ink500, 12f);

        if (r.Steps.Count == 0)
        {
            DrawCanvasText(canvas, font, "No timed build steps recorded.", x0, y0 + 28f, EditorTheme.InkDim, 11f);
            return;
        }

        // Compute total timeline span from top-level steps (or sum of all if flat)
        double topTotalMs = 0;
        double allSumMs = 0;
        for (int i = 0; i < r.Steps.Count; i++)
        {
            allSumMs += Math.Max(0.01, r.Steps[i].DurationMs);
            if (r.Steps[i].Depth == 0) topTotalMs += Math.Max(0.01, r.Steps[i].DurationMs);
        }
        double totalMs = Math.Max(1.0, topTotalMs > 0 ? topTotalMs : allSumMs);

        float nameColW = MathF.Min(290f, w * 0.36f);
        float durColW = 104f;
        float trackX = x0 + nameColW + 8f;
        float trackW = MathF.Max(80f, w - nameColW - durColW - 16f);

        // Subtle vertical 25% / 50% / 75% grid lines
        float rowsTop = y0 + 28f;
        float rowsBottom = rowsTop + r.Steps.Count * 24f;
        for (int g = 0; g <= 4; g++)
        {
            float gx = trackX + trackW * g / 4f;
            canvas.BeginPath();
            canvas.MoveTo(gx, rowsTop - 4f);
            canvas.LineTo(gx, rowsBottom);
            canvas.SetStrokeColor(Color.FromArgb(30, 255, 255, 255));
            canvas.SetStrokeWidth(1f);
            canvas.Stroke();
        }

        double topCursorMs = 0;
        double childCursorMs = 0;
        double parentStartMs = 0;
        double parentSpanMs = totalMs;

        for (int i = 0; i < r.Steps.Count; i++)
        {
            BuildStep st = r.Steps[i];
            float ry = rowsTop + i * 24f;
            if ((i & 1) == 1)
            {
                canvas.BeginPath();
                canvas.Rect(x0, ry, w, 22f);
                canvas.SetFillColor(Color.FromArgb(9, 255, 255, 255));
                canvas.Fill();
            }

            double startMs;
            if (st.Depth == 0)
            {
                startMs = topCursorMs;
                parentStartMs = startMs;
                parentSpanMs = Math.Max(0.01, st.DurationMs);
                childCursorMs = startMs;
                topCursorMs += Math.Max(0.01, st.DurationMs);
            }
            else
            {
                startMs = childCursorMs;
                childCursorMs = Math.Min(parentStartMs + parentSpanMs, childCursorMs + Math.Max(0.01, st.DurationMs));
            }

            float indent = MathF.Min(3, st.Depth) * 14f;
            string prefix = st.Depth > 0 ? "└ " : "";
            string label = TruncateLabel(prefix + st.Name, (int)((nameColW - indent) / 6.5f));
            DrawCanvasText(canvas, font, label, x0 + indent, ry + 4f,
                st.Depth == 0 ? Color.FromArgb(255, 236, 240, 246) : Color.FromArgb(255, 198, 206, 218), 11f);

            float bx = trackX + (float)(Math.Clamp(startMs / totalMs, 0.0, 1.0) * trackW);
            float bw = MathF.Max(3f, (float)(Math.Clamp(st.DurationMs / totalMs, 0.0, 1.0) * trackW));
            bw = MathF.Min(bw, trackX + trackW - bx);

            Color barCol = st.Depth == 0
                ? Color.FromArgb(255, 59, 130, 246)
                : Color.FromArgb(255, 45, 212, 191);
            if (st.DurationMs / totalMs > 0.30 && st.Depth > 0)
                barCol = Color.FromArgb(255, 245, 158, 11);

            canvas.BeginPath();
            canvas.RoundedRect(bx, ry + 4f, bw, 14f, 3, 3, 3, 3);
            canvas.SetFillColor(barCol);
            canvas.Fill();

            double pct = st.DurationMs * 100.0 / totalMs;
            string durStr = st.DurationMs >= 1000.0
                ? $"{st.DurationMs / 1000.0:F2}s ({pct:F0}%)"
                : $"{st.DurationMs:F0}ms ({pct:F0}%)";
            DrawCanvasText(canvas, font, durStr, trackX + trackW + 8f, ry + 4f, EditorTheme.Ink400, 10.5f);
        }
    }

    // ── Tab 1: Squarified Treemap + Searchable Assets & Files Table ─────────

    private void DrawAssetsAndFilesTab(Paper paper, FontFile font, float width, float height, BuildReport r)
    {
        using (paper.Row("br_af_bar").Width(width).Height(22).RowBetween(6).Enter())
        {
            var b0 = Origami.Button(paper, "br_af_m0", $"Packed Assets ({r.PackedAssets.Count})", () => _assetViewMode = 0).Height(20);
            if (_assetViewMode == 0) b0.Primary();
            b0.Show();

            var b1 = Origami.Button(paper, "br_af_m1", $"Output Files ({r.Files.Count})", () => _assetViewMode = 1).Height(20);
            if (_assetViewMode == 1) b1.Primary();
            b1.Show();

            paper.Box("br_af_sp");
            paper.Box("br_af_hint").Width(240).Height(22).IsNotInteractable()
                .Text(_assetViewMode == 0 ? "Click any packed asset row to ping in Project" : "Sorted descending by output size", font)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim)
                .Alignment(PaperTextAlignment.MiddleRight);
        }
        paper.Box("br_af_g1").Height(6).IsNotInteractable();

        _treemapW = width;
        _treemapH = 148f;
        paper.Box("br_treemap").Width(width).Height(_treemapH)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(6).IsNotInteractable()
            .OnPostLayout((handle, _) => paper.Draw(ref handle, _drawTreemapAction));

        paper.Box("br_af_g2").Height(6).IsNotInteractable();

        float tableH = MathF.Max(80f, height - 28f - _treemapH - 12f);
        Origami.ScrollView(paper, "br_af_scroll", width, tableH).Body(() =>
        {
            float innerW = width - 14f;
            string needle = _searchText.Trim();

            using (paper.Row("br_af_hdr").Width(innerW).Height(20).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
            {
                TableCell(paper, font, "af_h0", _assetViewMode == 0 ? "Source Asset Path" : "Output Relative Path", UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "af_h1", _assetViewMode == 0 ? "Type" : "Role", UnitValue.Pixels(126), EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "af_h2", "Size", UnitValue.Pixels(92), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "af_h3", "% Share", UnitValue.Pixels(68), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
            }

            if (_assetViewMode == 0)
            {
                long total = 0;
                for (int i = 0; i < r.PackedAssets.Count; i++) total += r.PackedAssets[i].PackedSizeBytes;
                total = Math.Max(1, total);

                int shown = 0;
                for (int i = 0; i < r.PackedAssets.Count && shown < 200; i++)
                {
                    PackedAssetInfo a = r.PackedAssets[i];
                    if (needle.Length > 0
                        && !a.SourceAssetPath.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        && !a.AssetType.Contains(needle, StringComparison.OrdinalIgnoreCase))
                        continue;

                    double pct = a.PackedSizeBytes * 100.0 / total;
                    Color bg = (shown & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;
                    Guid pingId = a.AssetGuid;

                    var row = paper.Row("br_pa_" + i).Width(innerW).Height(19).BackgroundColor(bg);
                    if (pingId != Guid.Empty)
                        row.OnClick(0, (_, _) => Selection.Ping(pingId));
                    using (row.Enter())
                    {
                        TableCell(paper, font, "br_pa0_" + i, a.SourceAssetPath, UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                        TableCell(paper, font, "br_pa1_" + i, a.AssetType, UnitValue.Pixels(126), GetAssetTypeColor(a.AssetType), PaperTextAlignment.MiddleLeft);
                        TableCell(paper, font, "br_pa2_" + i, FormatBytes(a.PackedSizeBytes), UnitValue.Pixels(92), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                        TableCell(paper, font, "br_pa3_" + i, $"{pct:F1}%", UnitValue.Pixels(68), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
                    }
                    shown++;
                }
            }
            else
            {
                long total = Math.Max(1, r.Summary.TotalSizeBytes);
                int shown = 0;
                for (int i = 0; i < r.Files.Count && shown < 200; i++)
                {
                    BuildFile f = r.Files[i];
                    if (needle.Length > 0
                        && !f.RelativePath.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        && !f.Role.Contains(needle, StringComparison.OrdinalIgnoreCase))
                        continue;

                    double pct = f.SizeBytes * 100.0 / total;
                    Color bg = (shown & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;
                    using (paper.Row("br_fl_" + i).Width(innerW).Height(19).BackgroundColor(bg).Enter())
                    {
                        TableCell(paper, font, "br_fl0_" + i, f.RelativePath, UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                        TableCell(paper, font, "br_fl1_" + i, f.Role, UnitValue.Pixels(126), GetRoleColor(f.Role), PaperTextAlignment.MiddleLeft);
                        TableCell(paper, font, "br_fl2_" + i, FormatBytes(f.SizeBytes), UnitValue.Pixels(92), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                        TableCell(paper, font, "br_fl3_" + i, $"{pct:F1}%", UnitValue.Pixels(68), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
                    }
                    shown++;
                }
            }
        });
    }

    private void DrawTreemapDeferred(Canvas canvas, Rect rect)
    {
        BuildReport? r = ActiveReport;
        FontFile? font = EditorTheme.DefaultFont;
        if (r == null || font == null) return;

        float x = (float)rect.Min.X + 8f;
        float y = (float)rect.Min.Y + 8f;
        float w = MathF.Max(100f, _treemapW - 16f);
        float h = MathF.Max(60f, _treemapH - 16f);

        var items = new List<(string Name, long Size, Color Color)>();
        if (_assetViewMode == 0)
        {
            for (int i = 0; i < r.PackedAssets.Count && i < 18; i++)
            {
                PackedAssetInfo a = r.PackedAssets[i];
                if (a.PackedSizeBytes <= 0) continue;
                items.Add((Path.GetFileName(a.SourceAssetPath), a.PackedSizeBytes, GetAssetTypeColor(a.AssetType)));
            }
        }
        else
        {
            for (int i = 0; i < r.Files.Count && i < 18; i++)
            {
                BuildFile f = r.Files[i];
                if (f.SizeBytes <= 0) continue;
                items.Add((Path.GetFileName(f.RelativePath), f.SizeBytes, GetRoleColor(f.Role)));
            }
        }

        if (items.Count == 0)
        {
            DrawCanvasText(canvas, font, "No sized items in this view.", x + 6f, y + 6f, EditorTheme.InkDim, 11f);
            return;
        }

        long remaining = 0;
        for (int i = 0; i < items.Count; i++) remaining += items[i].Size;
        if (remaining <= 0) return;

        float rx = x, ry = y, rw = w, rh = h;
        for (int i = 0; i < items.Count && rw > 4f && rh > 4f && remaining > 0; i++)
        {
            var item = items[i];
            float frac = Math.Clamp((float)((double)item.Size / remaining), 0.02f, 1f);
            float tx, ty, tw, th;
            if (rw >= rh)
            {
                tx = rx; ty = ry; tw = rw * frac; th = rh;
                rx += tw; rw -= tw;
            }
            else
            {
                tx = rx; ty = ry; tw = rw; th = rh * frac;
                ry += th; rh -= th;
            }
            remaining -= item.Size;

            canvas.BeginPath();
            canvas.RoundedRect(tx + 1f, ty + 1f, MathF.Max(1f, tw - 2f), MathF.Max(1f, th - 2f), 3, 3, 3, 3);
            canvas.SetFillColor(Color.FromArgb(200, item.Color.R, item.Color.G, item.Color.B));
            canvas.Fill();
            canvas.SetStrokeColor(Color.FromArgb(255, 22, 24, 30));
            canvas.SetStrokeWidth(1f);
            canvas.Stroke();

            if (tw >= 64f && th >= 30f)
            {
                string shortName = TruncateLabel(item.Name, (int)((tw - 10f) / 6.2f));
                DrawCanvasText(canvas, font, shortName, tx + 5f, ty + 5f, Color.FromArgb(255, 14, 16, 22), 10.5f);
                if (th >= 44f)
                    DrawCanvasText(canvas, font, FormatBytes(item.Size), tx + 5f, ty + 19f, Color.FromArgb(230, 14, 16, 22), 10f);
            }
        }
    }

    // ── Tab 2: Stripping Diagnostics & Build Messages ───────────────────────

    private void DrawStrippingAndMessagesTab(Paper paper, FontFile font, float width, float height, BuildReport r)
    {
        Origami.ScrollView(paper, "br_st_scroll", width, height).Body(() =>
        {
            float innerW = width - 14f;
            BuildStrippingInfo st = r.Stripping;

            using (paper.Row("br_st_kpis").Width(innerW).Height(74).RowBetween(8).Enter())
            {
                float cardW = (innerW - 24f) / 4f;
                DrawKpiCard(paper, font, "br_st_sc", "Scenes Processed",
                    st.ProcessedSceneCount.ToString(),
                    $"EditorOnly GOs stripped: {st.StrippedEditorOnlyGameObjects}",
                    EditorTheme.AccentText, cardW);

                DrawKpiCard(paper, font, "br_st_co", "Components Stripped",
                    st.StrippedEditorOnlyComponents.ToString(),
                    "[EditorOnlyComponent] removed",
                    Color.FromArgb(255, 134, 239, 172), cardW);

                double pct = st.ShaderVariantsCollected > 0
                    ? st.ShaderVariantsStripped * 100.0 / st.ShaderVariantsCollected
                    : 0.0;
                DrawKpiCard(paper, font, "br_st_sh", "Shader Variants Stripped",
                    $"{st.ShaderVariantsStripped} / {st.ShaderVariantsCollected}",
                    $"{pct:F1}% eliminated by hooks",
                    Color.FromArgb(255, 250, 204, 21), cardW);

                DrawKpiCard(paper, font, "br_st_as", "Filtered Assemblies",
                    st.FilteredAssembliesCount.ToString(),
                    "IFilterBuildAssemblies",
                    Color.FromArgb(255, 192, 132, 252), cardW);
            }

            paper.Box("br_st_g1").Height(8).IsNotInteractable();

            if (st.StrippedAssemblyNames.Count > 0 || st.StrippedShaderReasons.Count > 0)
            {
                using (paper.Column("br_st_details").Width(innerW).Height(UnitValue.Auto)
                    .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(10, 10, 8, 8).Enter())
                {
                    paper.Box("br_st_dt").Height(18).IsNotInteractable()
                        .Text("Stripping Breakdown", font).FontSize(EditorTheme.FontSizeSmall)
                        .TextColor(EditorTheme.AccentText).Alignment(PaperTextAlignment.MiddleLeft);

                    for (int i = 0; i < st.StrippedAssemblyNames.Count; i++)
                    {
                        paper.Box("br_sa_" + i).Height(18).IsNotInteractable()
                            .Text($"  • Filtered assembly: {st.StrippedAssemblyNames[i]}", font)
                            .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                            .Alignment(PaperTextAlignment.MiddleLeft);
                    }
                    for (int i = 0; i < st.StrippedShaderReasons.Count; i++)
                    {
                        paper.Box("br_sr_" + i).Height(18).IsNotInteractable()
                            .Text($"  • Shader hook: {st.StrippedShaderReasons[i]}", font)
                            .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                            .Alignment(PaperTextAlignment.MiddleLeft);
                    }
                }
                paper.Box("br_st_g2").Height(8).IsNotInteractable();
            }

            using (paper.Row("br_msg_bar").Width(innerW).Height(22).RowBetween(4).Enter())
            {
                paper.Box("br_msg_hdr").Width(140).Height(22).IsNotInteractable()
                    .Text($"Messages ({r.Messages.Count})", font).FontSize(EditorTheme.FontSizeSmall)
                    .TextColor(EditorTheme.AccentText).Alignment(PaperTextAlignment.MiddleLeft);
                DrawMsgFilterBtn(paper, "br_mf0", "All", 0);
                DrawMsgFilterBtn(paper, "br_mf1", $"Errors ({r.Summary.TotalErrors})", 1);
                DrawMsgFilterBtn(paper, "br_mf2", $"Warnings ({r.Summary.TotalWarnings})", 2);
                DrawMsgFilterBtn(paper, "br_mf3", "Info", 3);
            }
            paper.Box("br_msg_g").Height(4).IsNotInteractable();

            if (r.Messages.Count == 0)
            {
                paper.Box("br_msg_none").Height(26).IsNotInteractable()
                    .Text("No warnings or errors recorded for this build.", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim);
            }
            else
            {
                for (int i = 0; i < r.Messages.Count; i++)
                {
                    BuildReportMessage m = r.Messages[i];
                    if (_messageSeverityFilter == 1 && m.Severity != BuildMessageSeverity.Error) continue;
                    if (_messageSeverityFilter == 2 && m.Severity != BuildMessageSeverity.Warning) continue;
                    if (_messageSeverityFilter == 3 && m.Severity != BuildMessageSeverity.Info) continue;

                    Color badgeBg = m.Severity switch
                    {
                        BuildMessageSeverity.Error => Color.FromArgb(60, 239, 68, 68),
                        BuildMessageSeverity.Warning => Color.FromArgb(60, 245, 158, 11),
                        _ => Color.FromArgb(40, 59, 130, 246),
                    };
                    Color badgeFg = m.Severity switch
                    {
                        BuildMessageSeverity.Error => Color.FromArgb(255, 252, 165, 165),
                        BuildMessageSeverity.Warning => Color.FromArgb(255, 253, 224, 71),
                        _ => Color.FromArgb(255, 147, 197, 253),
                    };

                    using (paper.Row("br_m_" + i).Width(innerW).Height(26)
                        .BackgroundColor(EditorTheme.Neutral100).Rounded(4).Padding(8, 8, 0, 0).Margin(0, 0, 0, 3).RowBetween(8).Enter())
                    {
                        paper.Box("br_mb_" + i).Width(62).Height(18)
                            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                            .BackgroundColor(badgeBg).Rounded(3).IsNotInteractable()
                            .Text(m.Severity.ToString().ToUpperInvariant(), font).FontSize(9.5f)
                            .TextColor(badgeFg).Alignment(PaperTextAlignment.MiddleCenter);

                        paper.Box("br_mt_" + i).Width(UnitValue.StretchOne).Height(26).IsNotInteractable()
                            .Text(m.Content, font).FontSize(EditorTheme.FontSizeSmall)
                            .TextColor(EditorTheme.Ink500).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
                    }
                }
            }
        });
    }

    private void DrawMsgFilterBtn(Paper paper, string id, string label, int filter)
    {
        var btn = Origami.Button(paper, id, label, () => _messageSeverityFilter = filter).Height(20);
        if (_messageSeverityFilter == filter) btn.Primary();
        btn.Show();
    }

    // ── Tab 3: Build A vs B Comparison ──────────────────────────────────────

    private void DrawCompareTab(Paper paper, FontFile font, float width, float height)
    {
        BuildReport? cur = ActiveReport;
        BuildReport? bas = CompareReport;
        if (cur == null || bas == null || _selectedIndex == _compareIndex)
        {
            using (paper.Column("br_cmp_empty").Width(width).Height(height)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Enter())
            {
                EditorGUI.EmptyState(paper, "br_cmp_es",
                    "Click the [B] badge on another build in the left history list to compare size, timing, and asset deltas.", font);
            }
            return;
        }

        if (_cachedDiff == null || _cachedDiffA != _selectedIndex || _cachedDiffB != _compareIndex)
        {
            _cachedDiff = BuildReportDiff.Compare(bas, cur);
            _cachedDiffA = _selectedIndex;
            _cachedDiffB = _compareIndex;
        }

        BuildReportDiff diff = _cachedDiff;
        Origami.ScrollView(paper, "br_cmp_scroll", width, height).Body(() =>
        {
            float innerW = width - 14f;
            using (paper.Column("br_cmp_ban").Width(innerW).Height(68)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(10, 10, 6, 6).Enter())
            {
                paper.Box("br_cmp_t").Height(20).IsNotInteractable()
                    .Text($"Compare: {diff.BaselineLabel}  →  {diff.CurrentLabel}", font)
                    .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.AccentText)
                    .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();

                Color sizeCol = diff.DeltaTotalBytes > 0 ? EditorTheme.Red400
                    : diff.DeltaTotalBytes < 0 ? Color.FromArgb(255, 134, 239, 172) : EditorTheme.Ink500;
                paper.Box("br_cmp_d1").Height(18).IsNotInteractable()
                    .Text($"Δ Total Size: {FormatSignedBytes(diff.DeltaTotalBytes)}   ({FormatBytes(diff.BaselineTotalBytes)} → {FormatBytes(diff.CurrentTotalBytes)})", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(sizeCol)
                    .Alignment(PaperTextAlignment.MiddleLeft);

                string dtSign = diff.DeltaTotalSeconds >= 0 ? "+" : "";
                paper.Box("br_cmp_d2").Height(18).IsNotInteractable()
                    .Text($"Δ Build Time: {dtSign}{diff.DeltaTotalSeconds:F2}s    Δ Assets: {FormatSignedInt(diff.DeltaAssetCount)}    Δ Shaders Stripped: {FormatSignedInt(diff.DeltaShaderVariantsStripped)}", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                    .Alignment(PaperTextAlignment.MiddleLeft);
            }

            paper.Box("br_cmp_g1").Height(8).IsNotInteractable();
            paper.Box("br_cmp_fh").Width(innerW).Height(20).IsNotInteractable()
                .Text($"Changed Output Files ({diff.FileDeltas.Length})", font)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.AccentText)
                .Alignment(PaperTextAlignment.MiddleLeft);

            using (paper.Row("br_cf_hdr").Width(innerW).Height(20).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
            {
                TableCell(paper, font, "cf_h0", "Output File", UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "cf_h1", "Baseline", UnitValue.Pixels(86), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "cf_h2", "Current", UnitValue.Pixels(86), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "cf_h3", "Δ Size", UnitValue.Pixels(94), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
            }

            string needle = _searchText.Trim();
            int shown = 0;
            for (int i = 0; i < diff.FileDeltas.Length && shown < 80; i++)
            {
                ref readonly var fd = ref diff.FileDeltas[i];
                if (needle.Length > 0 && !fd.RelativePath.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    continue;
                Color dCol = fd.DeltaBytes > 0 ? EditorTheme.Red400
                    : fd.DeltaBytes < 0 ? Color.FromArgb(255, 134, 239, 172) : EditorTheme.InkDim;
                Color bg = (shown & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;
                string suffix = fd.IsAdded ? " [+NEW]" : fd.IsRemoved ? " [-DEL]" : "";

                using (paper.Row("br_cfr_" + i).Width(innerW).Height(19).BackgroundColor(bg).Enter())
                {
                    TableCell(paper, font, "br_cfr0_" + i, fd.RelativePath + suffix, UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                    TableCell(paper, font, "br_cfr1_" + i, FormatBytes(fd.BaselineBytes), UnitValue.Pixels(86), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "br_cfr2_" + i, FormatBytes(fd.CurrentBytes), UnitValue.Pixels(86), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "br_cfr3_" + i, FormatSignedBytes(fd.DeltaBytes), UnitValue.Pixels(94), dCol, PaperTextAlignment.MiddleRight);
                }
                shown++;
            }

            paper.Box("br_cmp_g2").Height(10).IsNotInteractable();
            paper.Box("br_cmp_ah").Width(innerW).Height(20).IsNotInteractable()
                .Text($"Changed Packed Assets ({diff.AssetDeltas.Length})", font)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.AccentText)
                .Alignment(PaperTextAlignment.MiddleLeft);

            using (paper.Row("br_ca_hdr").Width(innerW).Height(20).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
            {
                TableCell(paper, font, "ca_h0", "Asset Path", UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "ca_h1", "Baseline", UnitValue.Pixels(86), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "ca_h2", "Current", UnitValue.Pixels(86), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "ca_h3", "Δ Size", UnitValue.Pixels(94), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
            }

            shown = 0;
            for (int i = 0; i < diff.AssetDeltas.Length && shown < 80; i++)
            {
                ref readonly var ad = ref diff.AssetDeltas[i];
                if (needle.Length > 0 && !ad.SourceAssetPath.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    continue;
                Color dCol = ad.DeltaBytes > 0 ? EditorTheme.Red400
                    : ad.DeltaBytes < 0 ? Color.FromArgb(255, 134, 239, 172) : EditorTheme.InkDim;
                Color bg = (shown & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;

                using (paper.Row("br_car_" + i).Width(innerW).Height(19).BackgroundColor(bg).Enter())
                {
                    TableCell(paper, font, "br_car0_" + i, ad.SourceAssetPath, UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                    TableCell(paper, font, "br_car1_" + i, FormatBytes(ad.BaselineBytes), UnitValue.Pixels(86), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "br_car2_" + i, FormatBytes(ad.CurrentBytes), UnitValue.Pixels(86), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "br_car3_" + i, FormatSignedBytes(ad.DeltaBytes), UnitValue.Pixels(94), dCol, PaperTextAlignment.MiddleRight);
                }
                shown++;
            }
        });
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static Color GetRoleColor(string role) => role switch
    {
        "Executable/Package" => Color.FromArgb(255, 59, 130, 246),
        "Managed Assembly" => Color.FromArgb(255, 168, 85, 247),
        "Packed Assets" => Color.FromArgb(255, 34, 197, 94),
        "Shaders" => Color.FromArgb(255, 245, 158, 11),
        "Texture/Icon" => Color.FromArgb(255, 236, 72, 153),
        "Metadata/Config" => Color.FromArgb(255, 56, 189, 248),
        _ => Color.FromArgb(255, 148, 163, 184),
    };

    private static Color GetAssetTypeColor(string type) => type switch
    {
        "Texture" => Color.FromArgb(255, 236, 72, 153),
        "Mesh" => Color.FromArgb(255, 59, 130, 246),
        "Scene" => Color.FromArgb(255, 34, 197, 94),
        "Shader" => Color.FromArgb(255, 245, 158, 11),
        "Audio" => Color.FromArgb(255, 56, 189, 248),
        "Material" => Color.FromArgb(255, 168, 85, 247),
        "Prefab" => Color.FromArgb(255, 45, 212, 191),
        _ => Color.FromArgb(255, 148, 163, 184),
    };

    private static void TableCell(Paper paper, FontFile font, string id, string text, UnitValue width, Color color, PaperTextAlignment align)
    {
        paper.Box(id).Width(width).Height(19).Padding(4, 4, 0, 0).IsNotInteractable()
            .Text(text, font).FontSize(EditorTheme.FontSizeSmall).TextColor(color)
            .Alignment(align).TextTruncate();
    }

    private static void DrawCanvasText(Canvas canvas, FontFile font, string text, float x, float y, Color color, float size)
    {
        var layout = canvas.CreateLayout(text, new TextLayoutSettings
        { Font = font, PixelSize = size, LineHeight = 1f, Quality = FontQuality.Normal });
        canvas.DrawLayout(layout, x, y, color);
    }

    private static string TruncateLabel(string text, int maxChars)
    {
        if (maxChars <= 3) return string.Empty;
        return text.Length <= maxChars ? text : text.Substring(0, maxChars - 1) + "…";
    }

    private static string FormatBytes(long bytes)
    {
        long abs = Math.Abs(bytes);
        if (abs < 1024) return bytes + " B";
        if (abs < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (abs < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    private static string FormatSignedBytes(long delta) =>
        delta > 0 ? "+" + FormatBytes(delta) : FormatBytes(delta);

    private static string FormatSignedInt(int delta) =>
        delta > 0 ? "+" + delta : delta.ToString();
}
