// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Runtime.Profiling;
using XEngine.Runtime.RHI;
using XEngine.Scribe;
using XEngine.Vector;
using Color = System.Drawing.Color;
using PaperTextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// CoreCLR + RHI VRAM Memory Profiler window: captures point-in-time managed heap (Lengauer-Tarjan
/// Dominator Tree + shortest GC root paths), live RHI GPU/VRAM budget &amp; allocations, live and
/// disposed-zombie EngineObjects, live CoreCLR GCAllocationTick hotspots, automated audit rules,
/// Snapshot A vs B diff comparison, and <c>.xmem</c> binary archive persistence.
/// </summary>
public sealed class MemoryProfilerPanel : DockPanel
{
    [MenuItem("Window/Analysis/Memory Profiler", priority: 21)]
    private static void Open() => EditorApplication.Instance?.OpenPanel(typeof(MemoryProfilerPanel));

    public override string Title => "Memory Profiler";
    public override string Icon => EditorIcons.Database;
    public override Float2 MinimumSize => new(900f, 420f);

    private readonly List<MemorySnapshot> _snapshots = new();
    private int _selectedIndex = -1;
    private int _compareIndex = -1;
    private MemorySnapshotDiff? _cachedDiff;
    private int _cachedDiffA = -1;
    private int _cachedDiffB = -1;

    private int _activeTab; // 0=Summary, 1=GPU & Engine, 2=Managed, 3=Compare A/B, 4=Allocations
    private int _objectFilter; // 0=All, 1=RHI GPU, 2=EngineObjects, 3=Zombies, 4=Untracked
    private string _searchText = string.Empty;
    private int _selectedManagedRow = -1;
    private string _statusMessage = string.Empty;
    private bool _captureAllocStacks = true;

    private readonly Action<Canvas, Rect> _drawSummaryBarAction;
    private readonly Action<Canvas, Rect> _drawTreemapAction;
    private float _summaryBarW;
    private float _treemapW;
    private float _treemapH;

    internal int SnapshotCount => _snapshots.Count;
    internal int ActiveTab { get => _activeTab; set => _activeTab = Math.Clamp(value, 0, 4); }
    internal int SelectedIndex { get => _selectedIndex; set => _selectedIndex = value; }
    internal int CompareIndex { get => _compareIndex; set => _compareIndex = value; }

    public MemoryProfilerPanel()
    {
        _drawSummaryBarAction = DrawSummaryBarDeferred;
        _drawTreemapAction = DrawTreemapDeferred;
    }

    internal MemorySnapshot CaptureSnapshotNow(bool forceGc = false)
    {
        string label = $"Snapshot #{_snapshots.Count + 1}" + (forceGc ? " (GC)" : "");
        MemorySnapshot snap = CoreClrMemoryCollector.CaptureLiveSnapshot(
            label, includeManagedGraph: true, forceGcBeforeCapture: forceGc);
        AddSnapshot(snap);
        _statusMessage = $"Captured {label}";
        return snap;
    }

    internal void AddSnapshot(MemorySnapshot snap)
    {
        _snapshots.Add(snap);
        if (_selectedIndex >= 0 && _compareIndex < 0 && _snapshots.Count >= 2)
            _compareIndex = _selectedIndex;
        _selectedIndex = _snapshots.Count - 1;
        _selectedManagedRow = -1;
        _cachedDiff = null;
    }

    private MemorySnapshot? ActiveSnapshot =>
        _selectedIndex >= 0 && _selectedIndex < _snapshots.Count ? _snapshots[_selectedIndex] : null;

    private MemorySnapshot? CompareSnapshot =>
        _compareIndex >= 0 && _compareIndex < _snapshots.Count ? _snapshots[_compareIndex] : null;

    public override void OnGUI(Paper paper, float width, float height)
    {
        FontFile? font = EditorTheme.DefaultFont;
        if (font == null) return;
        using var scope = EditorProfiler.BeginCpuScope("MemoryProfiler");

        using (paper.Column("mem_root").Size(width, height).Padding(6, 6, 6, 6).Clip().Enter())
        {
            float contentW = width - 12f;
            DrawToolbar(paper, font, contentW);
            paper.Box("mem_tb_gap").Height(4).IsNotInteractable();

            float bodyH = MathF.Max(100f, height - 12f - 32f);
            float sidebarW = 216f;
            float mainW = MathF.Max(320f, contentW - sidebarW - 6f);

            using (paper.Row("mem_body").Width(contentW).Height(bodyH).RowBetween(6).Enter())
            {
                DrawSnapshotSidebar(paper, font, sidebarW, bodyH);
                DrawMainPane(paper, font, mainW, bodyH);
            }
        }
    }

    // ── Toolbar ─────────────────────────────────────────────────────────────

    private void DrawToolbar(Paper paper, FontFile font, float width)
    {
        var tracker = CoreClrMemoryCollector.AllocationTracker;
        using (paper.Row("mem_tb").Width(width).Height(26).RowBetween(4).Enter())
        {
            Origami.Button(paper, "mem_cap", "Capture Snapshot", () => CaptureSnapshotNow(forceGc: false))
                .Primary().Height(22).Show();
            Origami.Button(paper, "mem_cap_gc", "Capture + GC", () => CaptureSnapshotNow(forceGc: true))
                .Height(22).Show();

            var trackBtn = Origami.Button(paper, "mem_track", tracker.IsEnabled ? "Stop Allocs" : "Track Allocs", () =>
            {
                if (tracker.IsEnabled) tracker.Stop();
                else tracker.Start(_captureAllocStacks);
            }).Height(22);
            if (tracker.IsEnabled) trackBtn.Danger();
            trackBtn.Show();

            paper.Box("mem_tb_div").Width(1).Height(18)
                .Margin(2, 2, UnitValue.StretchOne, UnitValue.StretchOne)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            Origami.Button(paper, "mem_save", "Save .xmem", SaveActiveSnapshot).Height(22).Show();
            Origami.Button(paper, "mem_load", "Load .xmem", LoadSnapshotFromDisk).Height(22).Show();
            Origami.Button(paper, "mem_clear", "Clear", () =>
            {
                _snapshots.Clear();
                _selectedIndex = -1;
                _compareIndex = -1;
                _cachedDiff = null;
                _statusMessage = "Cleared snapshots";
            }).Height(22).Show();

            paper.Box("mem_tb_sp");

            string status = string.IsNullOrEmpty(_statusMessage)
                ? (tracker.IsEnabled ? "Live GCAllocationTick active" : $"{_snapshots.Count} snapshot(s)")
                : _statusMessage;
            paper.Box("mem_status").Width(240).Height(26).IsNotInteractable()
                .Text(status, font).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.InkDim).Alignment(PaperTextAlignment.MiddleRight).TextTruncate();
        }
    }

    private string DefaultSnapshotPath()
    {
        string root = Project.Current?.RootPath ?? Directory.GetCurrentDirectory();
        return Path.Combine(root, "Temp", "MemorySnapshot.xmem");
    }

    private void SaveActiveSnapshot()
    {
        MemorySnapshot? snap = ActiveSnapshot;
        if (snap == null)
        {
            _statusMessage = "No snapshot selected";
            return;
        }
        try
        {
            string path = DefaultSnapshotPath();
            MemorySnapshotArchive.Save(path, snap);
            _statusMessage = $"Saved {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _statusMessage = $"Save failed: {ex.Message}";
        }
    }

    private void LoadSnapshotFromDisk()
    {
        try
        {
            string path = DefaultSnapshotPath();
            if (!File.Exists(path))
            {
                _statusMessage = "No saved .xmem found";
                return;
            }
            MemorySnapshot loaded = MemorySnapshotArchive.Load(path);
            AddSnapshot(loaded);
            _statusMessage = $"Loaded {loaded.Label}";
        }
        catch (Exception ex)
        {
            _statusMessage = $"Load failed: {ex.Message}";
        }
    }

    // ── Left Sidebar: Snapshot List & A/B Pinning ───────────────────────────

    private void DrawSnapshotSidebar(Paper paper, FontFile font, float width, float height)
    {
        using (paper.Column("mem_side").Width(width).Height(height)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(6, 6, 6, 6).Enter())
        {
            paper.Box("mem_side_hdr").Height(20).IsNotInteractable()
                .Text($"Snapshots ({_snapshots.Count})", font).FontSize(EditorTheme.FontSize)
                .TextColor(EditorTheme.Ink500).Alignment(PaperTextAlignment.MiddleLeft);
            paper.Box("mem_side_gap").Height(4).IsNotInteractable();

            float listH = MathF.Max(40f, height - 36f);
            Origami.ScrollView(paper, "mem_snap_list", width - 12f, listH).Body(() =>
            {
                if (_snapshots.Count == 0)
                {
                    paper.Box("mem_side_empty").Height(40).IsNotInteractable()
                        .Text("Click Capture Snapshot to inspect CoreCLR & GPU memory.", font)
                        .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim);
                    return;
                }

                for (int i = _snapshots.Count - 1; i >= 0; i--)
                {
                    int idx = i;
                    MemorySnapshot s = _snapshots[i];
                    bool isA = idx == _selectedIndex;
                    bool isB = idx == _compareIndex;
                    Color bg = isA ? EditorTheme.Selected
                        : isB ? Color.FromArgb(45, 245, 158, 11)
                        : EditorTheme.Neutral200;

                    using (paper.Column("mem_sn_" + i).Width(width - 20f).Height(56)
                        .BackgroundColor(bg).Rounded(4).Padding(6, 6, 4, 4).Margin(0, 0, 0, 4)
                        .OnClick(0, (_, _) => { _selectedIndex = idx; _selectedManagedRow = -1; _cachedDiff = null; })
                        .Enter())
                    {
                        using (paper.Row("mem_sn_r1_" + i).Height(18).Enter())
                        {
                            string tag = isA ? "[A] " : isB ? "[B] " : "";
                            paper.Box("mem_sn_lbl_" + i).Width(UnitValue.StretchOne).Height(18).IsNotInteractable()
                                .Text(tag + s.Label, font).FontSize(EditorTheme.FontSizeSmall)
                                .TextColor(isA ? Color.White : EditorTheme.Ink500)
                                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();

                            if (!isA)
                            {
                                paper.Box("mem_sn_cmp_" + i).Width(26).Height(16)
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

                        string gpuTxt = s.HasRhiSnapshot ? FormatBytes(s.Rhi.TotalAllocatedBytes) : "N/A";
                        paper.Box("mem_sn_r2_" + i).Height(15).IsNotInteractable()
                            .Text($"RAM {FormatBytes(s.WorkingSetBytes)}  Heap {FormatBytes(s.ManagedHeapBytes)}", font)
                            .FontSize(10f).TextColor(isA ? Color.FromArgb(230, 255, 255, 255) : EditorTheme.Ink400)
                            .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();

                        paper.Box("mem_sn_r3_" + i).Height(15).IsNotInteractable()
                            .Text($"GPU {gpuTxt}  Audits {s.AuditFindings.Length}  Zombies {s.DisposedZombieCount}", font)
                            .FontSize(10f).TextColor(isA ? Color.FromArgb(215, 255, 255, 255) : EditorTheme.InkDim)
                            .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
                    }
                }
            });
        }
    }

    // ── Main Analytical Pane ────────────────────────────────────────────────

    private void DrawMainPane(Paper paper, FontFile font, float width, float height)
    {
        using (paper.Column("mem_main").Width(width).Height(height).Enter())
        {
            using (paper.Row("mem_tabs").Width(width).Height(24).RowBetween(4).Enter())
            {
                DrawTabButton(paper, "mem_t0", "Summary & Audits", 0);
                DrawTabButton(paper, "mem_t1", "GPU & Engine Objects", 1);
                DrawTabButton(paper, "mem_t2", "Managed Objects (CoreCLR)", 2);
                DrawTabButton(paper, "mem_t3", "Compare A vs B", 3);
                DrawTabButton(paper, "mem_t4", "Allocations", 4);
                paper.Box("mem_tabs_sp");
                if (_activeTab is 1 or 2 or 3)
                {
                    Origami.SearchField(paper, "mem_search", _searchText, v => _searchText = v ?? "")
                        .Placeholder("Filter name / type…").Width(170).Show();
                }
            }
            paper.Box("mem_tab_gap").Height(6).IsNotInteractable();

            float bodyH = MathF.Max(60f, height - 30f);
            MemorySnapshot? snap = ActiveSnapshot;
            if (snap == null && _activeTab != 4)
            {
                using (paper.Column("mem_empty_wrap").Width(width).Height(bodyH)
                    .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Enter())
                {
                    EditorGUI.EmptyState(paper, "mem_empty",
                        "No memory snapshot selected. Click Capture Snapshot to profile CoreCLR heap, RHI VRAM, and EngineObjects.", font);
                }
                return;
            }

            switch (_activeTab)
            {
                case 0: DrawSummaryTab(paper, font, width, bodyH, snap!); break;
                case 1: DrawGpuAndEngineTab(paper, font, width, bodyH, snap!); break;
                case 2: DrawManagedObjectsTab(paper, font, width, bodyH, snap!); break;
                case 3: DrawCompareTab(paper, font, width, bodyH); break;
                default: DrawAllocationsTab(paper, font, width, bodyH, snap); break;
            }
        }
    }

    private void DrawTabButton(Paper paper, string id, string label, int tabIndex)
    {
        var btn = Origami.Button(paper, id, label, () => _activeTab = tabIndex).Height(22);
        if (_activeTab == tabIndex) btn.Primary();
        btn.Show();
    }

    // ── Tab 0: Summary Stacked Bar + GC Generations + Automated Audits ──────

    private void DrawSummaryTab(Paper paper, FontFile font, float width, float height, MemorySnapshot s)
    {
        Origami.ScrollView(paper, "mem_sum_scroll", width, height).Body(() =>
        {
            float innerW = width - 14f;
            _summaryBarW = innerW;

            // 1. Stacked Memory Composition & VRAM Budget Canvas
            paper.Box("mem_sum_canvas").Width(innerW).Height(112)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).IsNotInteractable()
                .OnPostLayout((handle, _) => paper.Draw(ref handle, _drawSummaryBarAction));

            paper.Box("mem_sum_g1").Height(8).IsNotInteractable();

            // 2. CoreCLR GC Generation & RHI KPI Cards
            using (paper.Row("mem_kpi_row").Width(innerW).Height(96).RowBetween(8).Enter())
            {
                float cardW = (innerW - 16f) / 3f;
                DrawStatCard(paper, font, "mem_card_gc", "CoreCLR Managed Heap", cardW, new[]
                {
                    $"Live Heap {FormatBytes(s.ManagedHeapBytes)}   Committed {FormatBytes(s.ManagedCommittedBytes)}",
                    $"Gen0 {FormatBytes(s.Gen0SizeBytes)}  Gen1 {FormatBytes(s.Gen1SizeBytes)}  Gen2 {FormatBytes(s.Gen2SizeBytes)}",
                    $"LOH {FormatBytes(s.LohSizeBytes)}  POH {FormatBytes(s.PohSizeBytes)}  Frag {FormatBytes(s.ManagedFragmentedBytes)}",
                    $"GCs: Gen0={s.Gen0Collections}  Gen1={s.Gen1Collections}  Gen2={s.Gen2Collections}  Pinned={s.PinnedObjectCount}",
                });

                string[] rhiLines = s.HasRhiSnapshot
                    ? new[]
                    {
                        $"Backend: {s.Rhi.Backend}  ({s.Rhi.AdapterName})",
                        $"Tracked GPU: {FormatBytes(s.Rhi.TotalAllocatedBytes)}  OS Usage: {FormatBytes(s.Rhi.AdapterCurrentUsageBytes)}",
                        $"Textures {FormatBytes(s.Rhi.TextureBytes)} ({s.Rhi.TextureCount})   RTs {FormatBytes(s.Rhi.RenderTextureBytes)} ({s.Rhi.RenderTextureCount})",
                        $"Buffers {FormatBytes(s.Rhi.BufferBytes)} ({s.Rhi.BufferCount})   Pipelines {s.Rhi.PipelineCount}   AS {s.Rhi.AccelStructCount}",
                    }
                    : new[]
                    {
                        "No live RHI graphics device attached",
                        "Open with Vulkan / D3D12 / D3D11 for live VRAM",
                        "",
                        "",
                    };
                DrawStatCard(paper, font, "mem_card_rhi", "RHI / GPU VRAM", cardW, rhiLines);

                DrawStatCard(paper, font, "mem_card_eo", "EngineObject Registry", cardW, new[]
                {
                    $"Total Live Objects: {s.EngineObjects.Length}",
                    $"Estimated Payload: {FormatBytes(s.TotalEngineObjectBytes)}",
                    $"Disposed Zombies: {s.DisposedZombieCount}",
                    $"Managed Types Analyzed: {s.ManagedTypes.Length}",
                });
            }

            paper.Box("mem_sum_g2").Height(10).IsNotInteractable();

            // 3. Automated Audit Findings
            paper.Box("mem_aud_hdr").Width(innerW).Height(22).IsNotInteractable()
                .Text($"Automated Memory Audits ({s.AuditFindings.Length})", font)
                .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.AccentText)
                .Alignment(PaperTextAlignment.MiddleLeft);

            if (s.AuditFindings.Length == 0)
            {
                paper.Box("mem_aud_ok").Width(innerW).Height(28).Padding(8, 8, 0, 0)
                    .BackgroundColor(Color.FromArgb(35, 74, 222, 128)).Rounded(4).IsNotInteractable()
                    .Text("All automated memory hygiene checks passed (0 zombies, healthy VRAM & GC fragmentation).", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Green400)
                    .Alignment(PaperTextAlignment.MiddleLeft);
            }
            else
            {
                for (int i = 0; i < s.AuditFindings.Length; i++)
                {
                    ref readonly var f = ref s.AuditFindings[i];
                    Color bg = f.Severity == MemoryAuditSeverity.Critical ? Color.FromArgb(56, 220, 38, 38)
                        : f.Severity == MemoryAuditSeverity.Warning ? Color.FromArgb(44, 245, 158, 11)
                        : Color.FromArgb(40, 59, 130, 246);
                    Color accent = f.Severity == MemoryAuditSeverity.Critical ? Color.FromArgb(255, 252, 165, 165)
                        : f.Severity == MemoryAuditSeverity.Warning ? Color.FromArgb(255, 253, 224, 71)
                        : Color.FromArgb(255, 147, 197, 253);

                    using (paper.Column("mem_aud_" + i).Width(innerW).Height(46)
                        .BackgroundColor(bg).Rounded(4).Padding(8, 8, 4, 4).Margin(0, 0, 0, 4).Enter())
                    {
                        using (paper.Row("mem_aud_r1_" + i).Height(18).Enter())
                        {
                            paper.Box("mem_aud_t_" + i).Width(UnitValue.StretchOne).Height(18).IsNotInteractable()
                                .Text($"[{f.Severity}] [{f.Category}] {f.Title}", font)
                                .FontSize(EditorTheme.FontSizeSmall).TextColor(accent)
                                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
                            paper.Box("mem_aud_w_" + i).Width(120).Height(18).IsNotInteractable()
                                .Text($"Est. {FormatBytes(f.EstimatedWasteBytes)}", font)
                                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink500)
                                .Alignment(PaperTextAlignment.MiddleRight);
                        }
                        paper.Box("mem_aud_d_" + i).Height(16).IsNotInteractable()
                            .Text(f.Description, font).FontSize(10f).TextColor(EditorTheme.Ink400)
                            .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
                    }
                }
            }
        });
    }

    private void DrawSummaryBarDeferred(Canvas canvas, Rect r)
    {
        MemorySnapshot? s = ActiveSnapshot;
        FontFile? font = EditorTheme.DefaultFont;
        if (s == null || font == null) return;

        float x = (float)r.Min.X + 10f;
        float y = (float)r.Min.Y + 8f;
        float w = MathF.Max(100f, _summaryBarW - 20f);

        // Bar 1: Process Memory Composition
        long managed = Math.Max(0, s.ManagedHeapBytes);
        long gpu = s.HasRhiSnapshot ? Math.Max(0, s.Rhi.TotalAllocatedBytes) : 0;
        long total = Math.Max(s.WorkingSetBytes, managed + gpu);
        long nativeRest = Math.Max(0, total - managed - gpu);
        double denom = Math.Max(1.0, total);

        DrawCanvasText(canvas, font, $"Process Memory Breakdown — Total {FormatBytes(total)}", x, y, EditorTheme.Ink500, EditorTheme.FontSizeSmall);
        float barY = y + 18f;
        float barH = 22f;
        canvas.RectFilled(x, barY, w, barH, new Color32(34, 39, 48, 255));

        float wManaged = (float)(managed / denom) * w;
        float wGpu = (float)(gpu / denom) * w;
        float wNative = MathF.Max(0f, w - wManaged - wGpu);
        canvas.RectFilled(x, barY, wManaged, barH, new Color32(59, 130, 246, 225));
        canvas.RectFilled(x + wManaged, barY, wGpu, barH, new Color32(34, 197, 94, 225));
        canvas.RectFilled(x + wManaged + wGpu, barY, wNative, barH, new Color32(100, 116, 139, 190));

        DrawCanvasText(canvas, font,
            $"Blue: CoreCLR Managed ({FormatBytes(managed)})   Green: Tracked GPU/RHI ({FormatBytes(gpu)})   Slate: Native / Runtime ({FormatBytes(nativeRest)})",
            x, barY + barH + 4f, EditorTheme.InkDim, 10f);

        // Bar 2: OS Adapter VRAM Budget Utilization
        float vY = barY + barH + 22f;
        long budget = s.HasRhiSnapshot ? s.Rhi.AdapterBudgetBytes : 0;
        long usage = s.HasRhiSnapshot ? Math.Max(s.Rhi.AdapterCurrentUsageBytes, s.Rhi.TotalAllocatedBytes) : 0;
        string vLabel = budget > 0
            ? $"GPU VRAM Budget — {FormatBytes(usage)} / {FormatBytes(budget)} ({usage * 100.0 / budget:F1}%)"
            : $"GPU VRAM Tracked — {FormatBytes(usage)} (OS adapter budget unavailable)";
        DrawCanvasText(canvas, font, vLabel, x, vY, EditorTheme.Ink500, EditorTheme.FontSizeSmall);

        float vBarY = vY + 18f;
        canvas.RectFilled(x, vBarY, w, 14f, new Color32(34, 39, 48, 255));
        if (budget > 0)
        {
            float frac = Math.Clamp((float)(usage / (double)budget), 0f, 1f);
            Color32 vCol = frac > 0.8f ? new Color32(239, 68, 68, 235)
                : frac > 0.6f ? new Color32(245, 158, 11, 235)
                : new Color32(6, 182, 212, 225);
            canvas.RectFilled(x, vBarY, MathF.Max(2f, frac * w), 14f, vCol);
        }
    }

    private static void DrawStatCard(Paper paper, FontFile font, string id, string title, float width, string[] lines)
    {
        using (paper.Column(id).Width(width).Height(96)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(8, 8, 6, 6).Enter())
        {
            paper.Box(id + "_hdr").Height(18).IsNotInteractable()
                .Text(title, font).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.AccentText).Alignment(PaperTextAlignment.MiddleLeft);
            for (int i = 0; i < lines.Length; i++)
            {
                paper.Box($"{id}_l{i}").Height(16).IsNotInteractable()
                    .Text(lines[i], font).FontSize(10f)
                    .TextColor(EditorTheme.Ink400).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
            }
        }
    }

    // ── Tab 1: GPU Resources & EngineObject Treemap + Table ─────────────────

    private void DrawGpuAndEngineTab(Paper paper, FontFile font, float width, float height, MemorySnapshot s)
    {
        using (paper.Row("mem_obj_filters").Width(width).Height(22).RowBetween(4).Enter())
        {
            Origami.ButtonGroup(paper, "mem_obj_grp", _objectFilter, i => _objectFilter = i)
                .Joined()
                .Item("All").Item("RHI GPU").Item("EngineObjects").Item("Zombies").Item("Untracked")
                .Show();
        }
        paper.Box("mem_obj_g1").Height(5).IsNotInteractable();

        // Treemap canvas
        float treeH = 138f;
        _treemapW = width;
        _treemapH = treeH;
        paper.Box("mem_treemap").Width(width).Height(treeH)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Clip().IsNotInteractable()
            .OnPostLayout((handle, _) => paper.Draw(ref handle, _drawTreemapAction));
        paper.Box("mem_obj_g2").Height(6).IsNotInteractable();

        float tableH = MathF.Max(60f, height - 22f - 5f - treeH - 6f);
        Origami.ScrollView(paper, "mem_obj_tbl", width, tableH).Body(() =>
        {
            float innerW = width - 14f;
            using (paper.Row("mem_ot_hdr").Width(innerW).Height(20).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
            {
                TableCell(paper, font, "ot_h0", "Resource / Object", UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "ot_h1", "Category", UnitValue.Pixels(110), EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "ot_h2", "Details", UnitValue.Pixels(170), EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "ot_h3", "Flags", UnitValue.Pixels(88), EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "ot_h4", "Size", UnitValue.Pixels(84), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
            }

            string needle = _searchText.Trim();
            int row = 0;

            if ((_objectFilter == 0 || _objectFilter == 1) && s.HasRhiSnapshot && s.Rhi.Resources != null)
            {
                var rhiSorted = new List<RhiResourceEntry>(s.Rhi.Resources);
                rhiSorted.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                for (int i = 0; i < rhiSorted.Count && row < 200; i++)
                {
                    var r = rhiSorted[i];
                    if (needle.Length > 0 && !r.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        && !r.Format.Contains(needle, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string det = r.Width > 0 ? $"{r.Width}x{r.Height} m{r.MipLevels} {r.Format}" : r.Format;
                    DrawObjectRow(paper, font, innerW, row++, r.Name, $"RHI.{r.Category}", det, "GPU",
                        r.SizeBytes, EditorTheme.Green400, Guid.Empty);
                }
            }

            if (_objectFilter != 1)
            {
                var eoSorted = new List<MemoryEngineObjectEntry>(s.EngineObjects);
                eoSorted.Sort(static (a, b) => b.EstimatedBytes.CompareTo(a.EstimatedBytes));
                for (int i = 0; i < eoSorted.Count && row < 350; i++)
                {
                    var o = eoSorted[i];
                    if (_objectFilter == 3 && !o.IsDisposedZombie) continue;
                    if (_objectFilter == 4 && !o.IsUntrackedRuntime) continue;
                    if (needle.Length > 0 && !o.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        && !o.TypeName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        && !o.AssetPath.Contains(needle, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string det = o.TextureWidth > 0
                        ? $"{o.TextureWidth}x{o.TextureHeight} {(o.HasMipmaps ? "Mips" : "NoMips")} {o.TextureFormat}"
                        : o.AssetPath;
                    string flag = o.IsDisposedZombie ? "ZOMBIE" : o.IsUntrackedRuntime ? "Untracked" : "Tracked";
                    Color flagCol = o.IsDisposedZombie ? EditorTheme.Red400
                        : o.IsUntrackedRuntime ? EditorTheme.Amber400 : EditorTheme.InkDim;
                    DrawObjectRow(paper, font, innerW, row++, o.Name, o.TypeName, det, flag, o.EstimatedBytes, flagCol, o.AssetId);
                }
            }
        });
    }

    private static void DrawObjectRow(
        Paper paper, FontFile font, float width, int rowIdx,
        string name, string category, string details, string flags,
        long bytes, Color flagColor, Guid assetId)
    {
        Color bg = (rowIdx & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;
        using (paper.Row("mem_or_" + rowIdx).Width(width).Height(19).BackgroundColor(bg).Enter())
        {
            var nameBox = paper.Box("mem_orn_" + rowIdx).Width(UnitValue.StretchOne).Height(19).Padding(4, 4, 0, 0)
                .Text(string.IsNullOrEmpty(name) ? "(unnamed)" : name, font)
                .FontSize(EditorTheme.FontSizeSmall)
                .TextColor(assetId != Guid.Empty ? EditorTheme.AccentText : EditorTheme.Ink500)
                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
            if (assetId != Guid.Empty)
            {
                Guid pingId = assetId;
                nameBox.OnClick(0, (_, _) => Selection.Ping(pingId));
            }
            TableCell(paper, font, "mem_orc_" + rowIdx, category, UnitValue.Pixels(110), EditorTheme.Ink400, PaperTextAlignment.MiddleLeft);
            TableCell(paper, font, "mem_ord_" + rowIdx, details, UnitValue.Pixels(170), EditorTheme.InkDim, PaperTextAlignment.MiddleLeft);
            TableCell(paper, font, "mem_orf_" + rowIdx, flags, UnitValue.Pixels(88), flagColor, PaperTextAlignment.MiddleLeft);
            TableCell(paper, font, "mem_ors_" + rowIdx, FormatBytes(bytes), UnitValue.Pixels(84), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
        }
    }

    private void DrawTreemapDeferred(Canvas canvas, Rect r)
    {
        MemorySnapshot? s = ActiveSnapshot;
        FontFile? font = EditorTheme.DefaultFont;
        if (s == null || font == null) return;

        var items = new List<(string Label, long Bytes, Color32 Color)>();
        if (s.HasRhiSnapshot && s.Rhi.Resources != null)
        {
            for (int i = 0; i < s.Rhi.Resources.Length; i++)
            {
                var res = s.Rhi.Resources[i];
                if (res.SizeBytes <= 0) continue;
                Color32 col = res.Category switch
                {
                    RhiResourceCategory.RenderTexture => new Color32(6, 182, 212, 215),
                    RhiResourceCategory.Texture => new Color32(34, 197, 94, 215),
                    RhiResourceCategory.Buffer => new Color32(251, 146, 60, 215),
                    RhiResourceCategory.AccelerationStructure => new Color32(168, 85, 247, 215),
                    _ => new Color32(100, 116, 139, 200),
                };
                items.Add((res.Name, res.SizeBytes, col));
            }
        }
        if (items.Count == 0)
        {
            for (int i = 0; i < s.EngineObjects.Length; i++)
            {
                var o = s.EngineObjects[i];
                if (o.EstimatedBytes <= 0) continue;
                Color32 col = o.IsDisposedZombie ? new Color32(239, 68, 68, 225) : new Color32(59, 130, 246, 210);
                items.Add(($"{o.TypeName}: {o.Name}", o.EstimatedBytes, col));
            }
        }

        float x = (float)r.Min.X + 4f;
        float y = (float)r.Min.Y + 4f;
        float w = MathF.Max(40f, _treemapW - 8f);
        float h = MathF.Max(20f, _treemapH - 8f);

        if (items.Count == 0)
        {
            DrawCanvasText(canvas, font, "No sized GPU / EngineObject allocations recorded in this snapshot.",
                x + 6f, y + 6f, EditorTheme.InkDim, EditorTheme.FontSizeSmall);
            return;
        }

        items.Sort(static (a, b) => b.Bytes.CompareTo(a.Bytes));
        int take = Math.Min(items.Count, 18);
        long totalBytes = 0;
        for (int i = 0; i < take; i++) totalBytes += items[i].Bytes;
        if (totalBytes <= 0) return;

        // Slice-and-dice alternating split treemap layout
        float rx = x, ry = y, rw = w, rh = h;
        long rem = totalBytes;
        for (int i = 0; i < take && rw > 2f && rh > 2f; i++)
        {
            var item = items[i];
            float frac = Math.Clamp((float)(item.Bytes / (double)Math.Max(1, rem)), 0f, 1f);
            bool splitVertical = rw >= rh;
            float bx = rx, by = ry, bw, bh;
            if (splitVertical)
            {
                bw = MathF.Max(2f, rw * frac);
                bh = rh;
                rx += bw;
                rw -= bw;
            }
            else
            {
                bw = rw;
                bh = MathF.Max(2f, rh * frac);
                ry += bh;
                rh -= bh;
            }
            rem -= item.Bytes;

            canvas.RectFilled(bx + 1f, by + 1f, MathF.Max(1f, bw - 2f), MathF.Max(1f, bh - 2f), item.Color);
            if (bw >= 62f && bh >= 26f)
            {
                string shortLbl = item.Label.Length > 20 ? item.Label.Substring(0, 19) + "…" : item.Label;
                DrawCanvasText(canvas, font, shortLbl, bx + 4f, by + 4f, Color.White, 10f);
                DrawCanvasText(canvas, font, FormatBytes(item.Bytes), bx + 4f, by + 16f, Color.FromArgb(220, 255, 255, 255), 10f);
            }
        }
    }

    // ── Tab 2: All Managed Objects (CoreCLR Dominator + Shortest Root Path) ─

    private void DrawManagedObjectsTab(Paper paper, FontFile font, float width, float height, MemorySnapshot s)
    {
        const float RootInspectorH = 44f;
        float tableH = MathF.Max(60f, height - RootInspectorH - 6f);

        Origami.ScrollView(paper, "mem_mgd_scroll", width, tableH).Body(() =>
        {
            float innerW = width - 14f;
            using (paper.Row("mem_mt_hdr").Width(innerW).Height(20).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
            {
                TableCell(paper, font, "mt_h0", "Managed CLR Type", UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "mt_h1", "Instances", UnitValue.Pixels(76), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "mt_h2", "Shallow", UnitValue.Pixels(86), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "mt_h3", "Retained (Dom)", UnitValue.Pixels(102), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "mt_h4", "Shortest GC Root Path", UnitValue.Pixels(260), EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
            }

            string needle = _searchText.Trim();
            int shown = 0;
            for (int i = 0; i < s.ManagedTypes.Length && shown < 250; i++)
            {
                int rowIndex = i;
                ref readonly var m = ref s.ManagedTypes[i];
                if (needle.Length > 0 && !m.TypeName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    && !m.SampleRootPath.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool sel = rowIndex == _selectedManagedRow;
                Color bg = sel ? EditorTheme.Selected
                    : (shown & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;
                Color fg = sel ? Color.White : EditorTheme.Ink500;
                Color dim = sel ? Color.FromArgb(225, 255, 255, 255) : EditorTheme.InkDim;

                using (paper.Row("mem_mr_" + i).Width(innerW).Height(19).BackgroundColor(bg)
                    .OnClick(0, (_, _) => _selectedManagedRow = rowIndex).Enter())
                {
                    TableCell(paper, font, "mem_mr0_" + i, m.TypeName, UnitValue.StretchOne, fg, PaperTextAlignment.MiddleLeft);
                    TableCell(paper, font, "mem_mr1_" + i, m.InstanceCount.ToString(), UnitValue.Pixels(76), fg, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "mem_mr2_" + i, FormatBytes(m.ShallowBytes), UnitValue.Pixels(86), fg, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "mem_mr3_" + i, FormatBytes(m.RetainedBytes), UnitValue.Pixels(102), sel ? Color.White : EditorTheme.AccentText, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "mem_mr4_" + i, m.SampleRootPath, UnitValue.Pixels(260), dim, PaperTextAlignment.MiddleLeft);
                }
                shown++;
            }
        });

        paper.Box("mem_mgd_gap").Height(6).IsNotInteractable();

        string rootPathText = _selectedManagedRow >= 0 && _selectedManagedRow < s.ManagedTypes.Length
            ? $"GC Root Path ({s.ManagedTypes[_selectedManagedRow].TypeName}): {s.ManagedTypes[_selectedManagedRow].SampleRootPath}"
            : "Click any managed type row to inspect its shortest GC Root reference chain (computed via Lengauer-Tarjan Dominator analysis).";
        paper.Box("mem_root_box").Width(width).Height(RootInspectorH).Padding(8, 8, 4, 4)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(4).IsNotInteractable()
            .Text(rootPathText, font).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(EditorTheme.Ink400).Alignment(PaperTextAlignment.MiddleLeft);
    }

    // ── Tab 3: Snapshot A vs B Diff Comparison ──────────────────────────────

    private void DrawCompareTab(Paper paper, FontFile font, float width, float height)
    {
        MemorySnapshot? snapA = ActiveSnapshot;
        MemorySnapshot? snapB = CompareSnapshot;
        if (snapA == null || snapB == null || ReferenceEquals(snapA, snapB))
        {
            using (paper.Column("mem_cmp_empty").Width(width).Height(height)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Enter())
            {
                EditorGUI.EmptyState(paper, "mem_cmp_es",
                    "Capture at least 2 snapshots and click [B] on a baseline snapshot in the sidebar to compare Snapshot B -> A.", font);
            }
            return;
        }

        if (_cachedDiff == null || _cachedDiffA != _selectedIndex || _cachedDiffB != _compareIndex)
        {
            _cachedDiff = MemorySnapshotDiff.Compare(snapB, snapA); // Baseline B -> Target A
            _cachedDiffA = _selectedIndex;
            _cachedDiffB = _compareIndex;
        }

        MemorySnapshotDiff diff = _cachedDiff;
        Origami.ScrollView(paper, "mem_cmp_scroll", width, height).Body(() =>
        {
            float innerW = width - 14f;
            using (paper.Column("mem_cmp_banner").Width(innerW).Height(68)
                .BackgroundColor(EditorTheme.Neutral100).Rounded(6).Padding(10, 10, 6, 6).Enter())
            {
                paper.Box("mem_cmp_title").Height(20).IsNotInteractable()
                    .Text($"Diff: {diff.BaselineLabel}  →  {diff.TargetLabel}", font)
                    .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.AccentText)
                    .Alignment(PaperTextAlignment.MiddleLeft);
                paper.Box("mem_cmp_d1").Height(18).IsNotInteractable()
                    .Text($"Δ Working Set: {FormatSignedBytes(diff.DeltaWorkingSetBytes)}    Δ Managed Heap: {FormatSignedBytes(diff.DeltaManagedHeapBytes)}    Δ GPU Tracked: {FormatSignedBytes(diff.DeltaRhiAllocatedBytes)}", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink500)
                    .Alignment(PaperTextAlignment.MiddleLeft);
                paper.Box("mem_cmp_d2").Height(18).IsNotInteractable()
                    .Text($"Δ EngineObjects: +{diff.AddedObjects.Length} / -{diff.RemovedObjects.Length} ({FormatSignedBytes(diff.DeltaEngineObjectBytes)})    New Zombies: {diff.NewZombies.Length}", font)
                    .FontSize(EditorTheme.FontSizeSmall)
                    .TextColor(diff.NewZombies.Length > 0 ? EditorTheme.Red400 : EditorTheme.Ink400)
                    .Alignment(PaperTextAlignment.MiddleLeft);
            }

            paper.Box("mem_cmp_g1").Height(8).IsNotInteractable();
            paper.Box("mem_cmp_thdr").Width(innerW).Height(20).IsNotInteractable()
                .Text($"Managed Type Deltas ({diff.TypeDeltas.Length})", font)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.AccentText)
                .Alignment(PaperTextAlignment.MiddleLeft);

            using (paper.Row("mem_ct_hdr").Width(innerW).Height(20).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
            {
                TableCell(paper, font, "ct_h0", "CLR Type", UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "ct_h1", "Δ Count", UnitValue.Pixels(76), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "ct_h2", "Δ Shallow", UnitValue.Pixels(94), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "ct_h3", "Δ Retained", UnitValue.Pixels(102), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
            }

            string needle = _searchText.Trim();
            int shown = 0;
            for (int i = 0; i < diff.TypeDeltas.Length && shown < 150; i++)
            {
                ref readonly var td = ref diff.TypeDeltas[i];
                if (needle.Length > 0 && !td.TypeName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    continue;
                Color dCol = td.DeltaRetainedBytes > 0 ? EditorTheme.Red400
                    : td.DeltaRetainedBytes < 0 ? EditorTheme.Green400 : EditorTheme.InkDim;
                Color bg = (shown & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;

                using (paper.Row("mem_cr_" + i).Width(innerW).Height(19).BackgroundColor(bg).Enter())
                {
                    TableCell(paper, font, "mem_cr0_" + i, td.TypeName, UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                    TableCell(paper, font, "mem_cr1_" + i, td.DeltaCount >= 0 ? $"+{td.DeltaCount}" : td.DeltaCount.ToString(), UnitValue.Pixels(76), dCol, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "mem_cr2_" + i, FormatSignedBytes(td.DeltaShallowBytes), UnitValue.Pixels(94), dCol, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "mem_cr3_" + i, FormatSignedBytes(td.DeltaRetainedBytes), UnitValue.Pixels(102), dCol, PaperTextAlignment.MiddleRight);
                }
                shown++;
            }
        });
    }

    // ── Tab 4: Live CoreCLR GCAllocationTick Stream ─────────────────────────

    private void DrawAllocationsTab(Paper paper, FontFile font, float width, float height, MemorySnapshot? s)
    {
        var tracker = CoreClrMemoryCollector.AllocationTracker;
        AllocationHotspotEntry[] hotspots = tracker.IsEnabled
            ? tracker.SnapshotHotspots(100)
            : (s?.AllocationHotspots ?? Array.Empty<AllocationHotspotEntry>());

        using (paper.Row("mem_al_bar").Width(width).Height(22).RowBetween(6).Enter())
        {
            var stackBtn = Origami.Button(paper, "mem_al_st", "Capture Callstacks", () =>
            {
                _captureAllocStacks = !_captureAllocStacks;
                tracker.CaptureCallStacks = _captureAllocStacks;
            }).Height(20);
            if (_captureAllocStacks) stackBtn.Primary();
            stackBtn.Show();

            Origami.Button(paper, "mem_al_clr", "Clear Samples", () => tracker.Clear()).Height(20).Show();
            paper.Box("mem_al_info").Width(UnitValue.StretchOne).Height(22).IsNotInteractable()
                .Text(tracker.IsEnabled
                    ? $"Listening to CoreCLR GCAllocationTick (~100 KB quanta) — {hotspots.Length} allocating type(s)"
                    : "Click Track Allocs in the toolbar to record live CoreCLR allocation hotspots.", font)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim)
                .Alignment(PaperTextAlignment.MiddleRight).TextTruncate();
        }
        paper.Box("mem_al_gap").Height(6).IsNotInteractable();

        Origami.ScrollView(paper, "mem_al_scroll", width, MathF.Max(60f, height - 28f)).Body(() =>
        {
            float innerW = width - 14f;
            if (hotspots.Length == 0)
            {
                paper.Box("mem_al_empty").Height(26).IsNotInteractable()
                    .Text("No GCAllocationTick samples captured yet.", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim);
                return;
            }

            long maxBytes = Math.Max(1, hotspots[0].SampledBytes);
            using (paper.Row("mem_al_hdr").Width(innerW).Height(20).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
            {
                TableCell(paper, font, "al_h0", "Allocating CLR Type", UnitValue.Pixels(220), EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TableCell(paper, font, "al_h1", "Sampled Bytes", UnitValue.Pixels(94), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "al_h2", "Ticks", UnitValue.Pixels(54), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
                TableCell(paper, font, "al_h3", "Heap", UnitValue.Pixels(46), EditorTheme.Ink500, PaperTextAlignment.MiddleCenter);
                TableCell(paper, font, "al_h4", "Sample Callstack", UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
            }

            for (int i = 0; i < hotspots.Length; i++)
            {
                ref readonly var h = ref hotspots[i];
                Color bg = (i & 1) == 1 ? Color.FromArgb(16, 255, 255, 255) : Color.Transparent;
                using (paper.Row("mem_ar_" + i).Width(innerW).Height(19).BackgroundColor(bg).Enter())
                {
                    TableCell(paper, font, "mem_ar0_" + i, h.TypeName, UnitValue.Pixels(220), EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                    TableCell(paper, font, "mem_ar1_" + i, FormatBytes(h.SampledBytes), UnitValue.Pixels(94),
                        h.SampledBytes > maxBytes / 2 ? EditorTheme.Red400 : EditorTheme.Amber400, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "mem_ar2_" + i, h.TickCount.ToString(), UnitValue.Pixels(54), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
                    TableCell(paper, font, "mem_ar3_" + i, h.IsLargeObject ? "LOH" : "SOH", UnitValue.Pixels(46),
                        h.IsLargeObject ? EditorTheme.Red400 : EditorTheme.InkDim, PaperTextAlignment.MiddleCenter);
                    TableCell(paper, font, "mem_ar4_" + i, h.SampleStack, UnitValue.StretchOne, EditorTheme.InkDim, PaperTextAlignment.MiddleLeft);
                }
            }
        });
    }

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
}
