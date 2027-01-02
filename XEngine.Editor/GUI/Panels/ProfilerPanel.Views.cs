// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Runtime.Profiling;
using XEngine.Runtime.Rendering;
using XEngine.Scribe;
using XEngine.Vector;
using Color = System.Drawing.Color;
using PaperTextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

public sealed partial class ProfilerPanel
{
    private sealed class ScopeTreeNode
    {
        public int Id;
        public byte CategoryId;
        public string PathKey = string.Empty;
        public long TotalTicks;
        public long ChildTicks;
        public long TotalGcAllocBytes;
        public long ChildGcAllocBytes;
        public int Calls;
        public readonly List<ScopeTreeNode> Children = new();
    }

    private sealed class TimelineLane
    {
        public int ThreadId;
        public string Name = string.Empty;
        public bool IsGpuLane;
        public int MaxDepth;
        public readonly List<TimelineBar> Bars = new();
    }

    private struct TimelineBar
    {
        public int ScopeIndex;
        public string Name;
        public byte CategoryId;
        public byte Depth;
        public float StartNorm; // 0..1 relative to frame window
        public float EndNorm;
        public double DurationMs;
        public int GcAllocBytes;
    }

    private readonly List<ScopeTreeNode> _treeRoots = new();
    private readonly List<(ScopeTreeNode node, int depth)> _treeRows = new();
    private readonly List<TimelineLane> _timelineLanes = new();
    private double _timelineFrameSpanMs = 16.67;

    // ── Header Bar for Selected Frame Views ─────────────────────────────────

    private void DrawScopeViewHeader(Paper paper, FontFile font, float width, FrameSample s, int frameNumber)
    {
        using (paper.Row("prof_scope_tabs").Width(width).Height(24).RowBetween(4).Enter())
        {
            DrawViewTab(paper, "prof_view_h", "Hierarchy", 0);
            DrawViewTab(paper, "prof_view_t", "Timeline", 1);
            DrawViewTab(paper, "prof_view_r", "Details & Raw", 2);

            if (_scopeView == 0)
            {
                Origami.SearchField(paper, "prof_tree_search", _searchFilter, v => _searchFilter = v ?? "")
                    .Placeholder("Filter scopes…").Width(170).Show();
            }
            else if (_scopeView == 1)
            {
                Origami.Button(paper, "prof_tl_fit", "Fit", () => { _timelineZoom = 1f; _timelinePan = 0f; })
                    .Height(20).Width(36).Show();
                Origami.Button(paper, "prof_tl_zi", "+", () => _timelineZoom = MathF.Min(32f, _timelineZoom * 1.5f))
                    .Height(20).Width(24).Show();
                Origami.Button(paper, "prof_tl_zo", "-", () =>
                {
                    _timelineZoom = MathF.Max(1f, _timelineZoom / 1.5f);
                    _timelinePan = Math.Clamp(_timelinePan, 0f, MathF.Max(0f, 1f - 1f / _timelineZoom));
                }).Height(20).Width(24).Show();
            }

            paper.Box("prof_hdr_sp");

            string gpuTxt = s.GpuFrameMs >= 0f ? $"  GPU {s.GpuFrameMs:0.00} ms" : "";
            string summaryText = $"Frame #{frameNumber}  CPU {s.FrameMs:0.00} ms{gpuTxt}  Alloc {FormatBytes(s.GcAllocBytes)}  Threads {s.ThreadCount}";
            paper.Box("prof_hdr_sum").Width(390).Height(24).IsNotInteractable()
                .Text(summaryText, font).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Alignment(PaperTextAlignment.MiddleRight).TextTruncate();
        }
    }

    private void DrawViewTab(Paper paper, string id, string label, int index)
    {
        var btn = Origami.Button(paper, id, label, () => _scopeView = index).Height(22);
        if (_scopeView == index) btn.Primary();
        btn.Show();
    }

    // ── Build Aggregated Hierarchy & Multi-Thread Timeline ──────────────────

    private void EnsureScopeViews(int slot)
    {
        ref readonly FrameSample sample = ref _history[slot];
        bool needsRebuild = slot != _builtSlot || sample.FrameIndex != _builtFrameIndex;
        bool needsFlatten = needsRebuild
            || !string.Equals(_searchFilter, _builtSearch, StringComparison.Ordinal)
            || _sortColumn != _builtSortColumn
            || _sortDescending != _builtSortDesc;

        if (!needsRebuild && !needsFlatten) return;

        if (needsRebuild)
        {
            _builtSlot = slot;
            _builtFrameIndex = sample.FrameIndex;
            _selectedTimelineIndex = -1;
            _treeRoots.Clear();
            _timelineLanes.Clear();

            ProfilerFrames.Entry[]? scopes = _scopeHistory[slot];
            ProfilerGpuPassTiming[]? gpuPasses = _gpuPassHistory[slot];
            BuildScopeTree(scopes);
            BuildMultiThreadTimeline(sample, scopes, gpuPasses);
        }

        _builtSearch = _searchFilter;
        _builtSortColumn = _sortColumn;
        _builtSortDesc = _sortDescending;
        RebuildFlattenedTreeRows();
    }

    private void BuildScopeTree(ProfilerFrames.Entry[]? scopes)
    {
        if (scopes == null || scopes.Length == 0) return;

        // Separate parent stack per thread id so multi-thread entries aggregate cleanly.
        var stacksByThread = new Dictionary<int, ScopeTreeNode?[]>(4);

        for (int i = 0; i < scopes.Length; i++)
        {
            ref readonly ProfilerFrames.Entry e = ref scopes[i];
            if (!stacksByThread.TryGetValue(e.ThreadId, out ScopeTreeNode?[]? stack))
            {
                stack = new ScopeTreeNode?[64];
                stacksByThread[e.ThreadId] = stack;
            }

            int depth = Math.Min(e.Depth, (byte)63);
            long span = Math.Max(0, e.EndTicks - e.StartTicks);
            ScopeTreeNode? parent = depth > 0 ? stack[depth - 1] : null;
            List<ScopeTreeNode> siblings = parent?.Children ?? _treeRoots;

            ScopeTreeNode? node = null;
            for (int c = 0; c < siblings.Count; c++)
            {
                if (siblings[c].Id == e.Id)
                {
                    node = siblings[c];
                    break;
                }
            }
            if (node == null)
            {
                string key = parent == null ? e.Id.ToString() : $"{parent.PathKey}/{e.Id}";
                node = new ScopeTreeNode { Id = e.Id, CategoryId = e.CategoryId, PathKey = key };
                siblings.Add(node);
            }
            node.Calls++;
            node.TotalTicks += span;
            node.TotalGcAllocBytes += e.GcAllocBytes;
            if (parent != null)
            {
                parent.ChildTicks += span;
                parent.ChildGcAllocBytes += e.GcAllocBytes;
            }
            stack[depth] = node;
        }
    }

    private void RebuildFlattenedTreeRows()
    {
        _treeRows.Clear();
        string needle = _searchFilter.Trim();
        SortAndFlatten(_treeRoots, 0, needle);
    }

    private void SortAndFlatten(List<ScopeTreeNode> nodes, int depth, string needle)
    {
        nodes.Sort((a, b) =>
        {
            int cmp = _sortColumn switch
            {
                0 => string.Compare(ResolveMarkerName(a.Id), ResolveMarkerName(b.Id), StringComparison.OrdinalIgnoreCase),
                2 => Math.Max(0, a.TotalTicks - a.ChildTicks).CompareTo(Math.Max(0, b.TotalTicks - b.ChildTicks)),
                3 => a.Calls.CompareTo(b.Calls),
                4 => a.TotalGcAllocBytes.CompareTo(b.TotalGcAllocBytes),
                _ => a.TotalTicks.CompareTo(b.TotalTicks),
            };
            return _sortDescending ? -cmp : cmp;
        });

        for (int i = 0; i < nodes.Count; i++)
        {
            ScopeTreeNode node = nodes[i];
            if (needle.Length > 0 && !SubtreeMatches(node, needle))
                continue;

            _treeRows.Add((node, depth));
            if (node.Children.Count > 0 && (needle.Length > 0 || !_collapsedPaths.Contains(node.PathKey)))
                SortAndFlatten(node.Children, depth + 1, needle);
        }
    }

    private bool SubtreeMatches(ScopeTreeNode node, string needle)
    {
        if (ResolveMarkerName(node.Id).Contains(needle, StringComparison.OrdinalIgnoreCase))
            return true;
        for (int i = 0; i < node.Children.Count; i++)
            if (SubtreeMatches(node.Children[i], needle))
                return true;
        return false;
    }

    private void BuildMultiThreadTimeline(
        in FrameSample sample,
        ProfilerFrames.Entry[]? scopes,
        ProfilerGpuPassTiming[]? gpuPasses)
    {
        long minTick = sample.StartTicks;
        long maxTick = sample.EndTicks;

        if (scopes != null && scopes.Length > 0)
        {
            if (minTick <= 0 || maxTick <= minTick)
            {
                minTick = long.MaxValue;
                maxTick = long.MinValue;
                for (int i = 0; i < scopes.Length; i++)
                {
                    if (scopes[i].StartTicks > 0 && scopes[i].StartTicks < minTick) minTick = scopes[i].StartTicks;
                    if (scopes[i].EndTicks > maxTick) maxTick = scopes[i].EndTicks;
                }
            }
            else
            {
                for (int i = 0; i < scopes.Length; i++)
                {
                    if (scopes[i].StartTicks > 0 && scopes[i].StartTicks < minTick) minTick = scopes[i].StartTicks;
                    if (scopes[i].EndTicks > maxTick) maxTick = scopes[i].EndTicks;
                }
            }
        }

        long spanTicks = Math.Max(1L, maxTick - minTick);
        _timelineFrameSpanMs = Math.Max(0.1, spanTicks * _activeMsPerTick);

        if (scopes != null && scopes.Length > 0)
        {
            var laneMap = new Dictionary<int, TimelineLane>(4);
            int mainTid = ProfilerFrames.MainThreadId;

            for (int i = 0; i < scopes.Length; i++)
            {
                ref readonly ProfilerFrames.Entry e = ref scopes[i];
                if (e.EndTicks < e.StartTicks) continue;

                if (!laneMap.TryGetValue(e.ThreadId, out TimelineLane? lane))
                {
                    lane = new TimelineLane
                    {
                        ThreadId = e.ThreadId,
                        Name = ResolveThreadName(e.ThreadId),
                    };
                    laneMap[e.ThreadId] = lane;
                    if (e.ThreadId == mainTid)
                        _timelineLanes.Insert(0, lane);
                    else
                        _timelineLanes.Add(lane);
                }

                float sNorm = (float)Math.Clamp((e.StartTicks - minTick) / (double)spanTicks, 0.0, 1.0);
                float eNorm = (float)Math.Clamp((e.EndTicks - minTick) / (double)spanTicks, sNorm, 1.0);
                byte depth = Math.Min(e.Depth, (byte)7);
                if (depth > lane.MaxDepth) lane.MaxDepth = depth;

                lane.Bars.Add(new TimelineBar
                {
                    ScopeIndex = i,
                    Name = ResolveMarkerName(e.Id),
                    CategoryId = e.CategoryId,
                    Depth = depth,
                    StartNorm = sNorm,
                    EndNorm = eNorm,
                    DurationMs = (e.EndTicks - e.StartTicks) * _activeMsPerTick,
                    GcAllocBytes = e.GcAllocBytes,
                });
            }
        }

        // Dedicated GPU Pass swimlane from hardware command-buffer timestamps
        if (gpuPasses != null && gpuPasses.Length > 0)
        {
            var gpuLane = new TimelineLane
            {
                ThreadId = -1,
                Name = "GPU Passes",
                IsGpuLane = true,
                MaxDepth = 0,
            };
            double totalGpuMs = 0;
            for (int i = 0; i < gpuPasses.Length; i++)
                totalGpuMs += Math.Max(0.001, gpuPasses[i].DurationMs);
            double denomMs = Math.Max(_timelineFrameSpanMs, totalGpuMs);
            double cursor = 0;
            for (int i = 0; i < gpuPasses.Length; i++)
            {
                double d = Math.Max(0.001, gpuPasses[i].DurationMs);
                float sNorm = (float)Math.Clamp(cursor / denomMs, 0.0, 1.0);
                float eNorm = (float)Math.Clamp((cursor + d) / denomMs, sNorm, 1.0);
                gpuLane.Bars.Add(new TimelineBar
                {
                    ScopeIndex = -100 - i,
                    Name = string.IsNullOrEmpty(gpuPasses[i].Name) ? $"Pass #{i}" : gpuPasses[i].Name,
                    CategoryId = ProfilerCategory.Gpu.Id,
                    Depth = 0,
                    StartNorm = sNorm,
                    EndNorm = eNorm,
                    DurationMs = gpuPasses[i].DurationMs,
                    GcAllocBytes = 0,
                });
                cursor += d;
            }
            _timelineLanes.Add(gpuLane);
        }
    }

    // ── View 0: Collapsible, Sortable, Searchable Hierarchy ─────────────────

    private void DrawSelectedFrameDetails(Paper paper, FontFile font, float width, FrameSample s, int frameNumber)
    {
        if (_scopeView == 0)
            DrawScopeTree(paper, font, width);
        else
            DrawModuleDetailsAndRaw(paper, font, width, s, frameNumber);
    }

    private void DrawScopeTree(Paper paper, FontFile font, float width)
    {
        if (_treeRows.Count == 0)
        {
            paper.Box("prof_tree_empty").Height(22).IsNotInteractable()
                .Text(string.IsNullOrEmpty(_searchFilter)
                    ? "No marker scopes recorded for this frame."
                    : $"No scopes match \"{_searchFilter}\".", font)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft);
            return;
        }

        double frameTicks = 0;
        for (int i = 0; i < _treeRoots.Count; i++) frameTicks += _treeRoots[i].TotalTicks;
        if (frameTicks <= 0) frameTicks = 1;

        using (paper.Row("prof_tree_hdr").Width(width).Height(22).BackgroundColor(EditorTheme.Neutral200).Rounded(3).Enter())
        {
            SortHeaderCell(paper, font, "prof_th_n", "Scope Name", 0, UnitValue.StretchOne);
            SortHeaderCell(paper, font, "prof_th_t", "Total ms", 1, UnitValue.Pixels(76));
            SortHeaderCell(paper, font, "prof_th_s", "Self ms", 2, UnitValue.Pixels(74));
            SortHeaderCell(paper, font, "prof_th_c", "Calls", 3, UnitValue.Pixels(54));
            SortHeaderCell(paper, font, "prof_th_g", "GC Alloc", 4, UnitValue.Pixels(76));
            TreeCell(paper, font, "prof_th_p", "Total %", UnitValue.Pixels(56), EditorTheme.Ink500, PaperTextAlignment.MiddleRight);
        }

        int shown = Math.Min(_treeRows.Count, 500);
        for (int i = 0; i < shown; i++)
        {
            var (node, depth) = _treeRows[i];
            double totalMs = node.TotalTicks * _activeMsPerTick;
            double selfMs = Math.Max(0, node.TotalTicks - node.ChildTicks) * _activeMsPerTick;
            double percent = node.TotalTicks / frameTicks * 100.0;
            bool hasKids = node.Children.Count > 0;
            bool collapsed = hasKids && _collapsedPaths.Contains(node.PathKey);
            Color rowBg = (i & 1) == 1 ? Color.FromArgb(18, 255, 255, 255) : Color.Transparent;

            using (paper.Row("prof_tr" + i).Width(width).Height(19).BackgroundColor(rowBg).Enter())
            {
                float indentPx = Math.Min(depth, 8) * 14f;
                if (indentPx > 0f)
                    paper.Box("prof_ti" + i).Width(indentPx).Height(19).IsNotInteractable();

                if (hasKids)
                {
                    string key = node.PathKey;
                    paper.Box("prof_tc_exp" + i).Width(16).Height(19)
                        .Text(collapsed ? "▸" : "▾", font).FontSize(EditorTheme.FontSizeSmall)
                        .TextColor(EditorTheme.Ink400).Alignment(PaperTextAlignment.MiddleCenter)
                        .OnClick(0, (_, _) =>
                        {
                            if (!_collapsedPaths.Add(key))
                                _collapsedPaths.Remove(key);
                            _builtSortColumn = -1; // trigger re-flatten
                        });
                }
                else
                {
                    paper.Box("prof_tc_sp" + i).Width(16).Height(19).IsNotInteractable();
                }

                // Category color pip
                paper.Box("prof_tc_dot" + i).Width(6).Height(6)
                    .Margin(0, 5, UnitValue.StretchOne, UnitValue.StretchOne)
                    .BackgroundColor(FromRgba(ProfilerCategory.ColorOf(node.CategoryId)))
                    .Rounded(2).IsNotInteractable();

                TreeCell(paper, font, "prof_tc_n" + i, ResolveMarkerName(node.Id),
                    UnitValue.StretchOne, EditorTheme.Ink500, PaperTextAlignment.MiddleLeft);
                TreeCell(paper, font, "prof_tc_t" + i, $"{totalMs:F3}", UnitValue.Pixels(76), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
                TreeCell(paper, font, "prof_tc_s" + i, $"{selfMs:F3}", UnitValue.Pixels(74), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
                TreeCell(paper, font, "prof_tc_c" + i, node.Calls.ToString(), UnitValue.Pixels(54), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);

                Color allocColor = node.TotalGcAllocBytes >= 4096 ? EditorTheme.Red400
                    : node.TotalGcAllocBytes > 0 ? EditorTheme.Amber400 : EditorTheme.InkDim;
                TreeCell(paper, font, "prof_tc_g" + i, FormatBytes(node.TotalGcAllocBytes), UnitValue.Pixels(76), allocColor, PaperTextAlignment.MiddleRight);
                TreeCell(paper, font, "prof_tc_p" + i, $"{percent:F1}%", UnitValue.Pixels(56), EditorTheme.Ink400, PaperTextAlignment.MiddleRight);
            }
        }
        if (_treeRows.Count > shown)
        {
            paper.Box("prof_tree_more").Height(18).IsNotInteractable()
                .Text($"… {_treeRows.Count - shown} more scopes (use search to narrow)", font)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft);
        }
    }

    private void SortHeaderCell(Paper paper, FontFile font, string id, string label, int colIndex, UnitValue width)
    {
        string suffix = _sortColumn == colIndex ? (_sortDescending ? " ▼" : " ▲") : "";
        PaperTextAlignment align = colIndex == 0 ? PaperTextAlignment.MiddleLeft : PaperTextAlignment.MiddleRight;
        paper.Box(id).Width(width).Height(22).Padding(4, 4, 0, 0)
            .Text(label + suffix, font).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(_sortColumn == colIndex ? EditorTheme.AccentText : EditorTheme.Ink500)
            .Alignment(align)
            .OnClick(0, (_, _) =>
            {
                if (_sortColumn == colIndex) _sortDescending = !_sortDescending;
                else { _sortColumn = colIndex; _sortDescending = colIndex != 0; }
            });
    }

    private static void TreeCell(Paper paper, FontFile font, string id, string text, UnitValue width, Color color, PaperTextAlignment align)
    {
        paper.Box(id).Width(width).Height(19).Padding(2, 4, 0, 0).IsNotInteractable()
            .Text(text, font).TextColor(color)
            .FontSize(EditorTheme.FontSizeSmall).Alignment(align).TextTruncate();
    }

    // ── View 1: True Time-Aligned Multi-Thread Swimlane Timeline ────────────

    private void DrawMultiThreadTimeline(Paper paper, FontFile font, float width, float height, FrameSample sample)
    {
        if (_timelineLanes.Count == 0)
        {
            paper.Box("prof_tl_empty").Width(width).Height(24).IsNotInteractable()
                .Text("No multi-thread scope timings recorded for this frame.", font)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft);
            return;
        }

        const float InspectorBarH = 22f;
        float canvasH = MathF.Max(60f, height - InspectorBarH - 4f);
        _timelineCanvasW = width;
        _timelineCanvasH = canvasH;

        paper.Box("prof_tl_canvas").Width(width).Height(canvasH)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(4).Clip()
            .OnScroll(e =>
            {
                float prevZoom = _timelineZoom;
                float factor = e.Delta > 0f ? 1.25f : 0.8f;
                _timelineZoom = Math.Clamp(_timelineZoom * factor, 1f, 32f);
                if (MathF.Abs(_timelineZoom - prevZoom) > 0.0001f)
                    _timelinePan = Math.Clamp(_timelinePan, 0f, MathF.Max(0f, 1f - 1f / _timelineZoom));
            })
            .OnDragging(e =>
            {
                float plotW = MathF.Max(1f, width - ChartLabelW - 8f);
                float deltaNorm = -(float)e.Delta.X / (plotW * _timelineZoom);
                _timelinePan = Math.Clamp(_timelinePan + deltaNorm, 0f, MathF.Max(0f, 1f - 1f / _timelineZoom));
            })
            .OnClick(0, (_, e) => PickTimelineBar((float)e.RelativePosition.X, (float)e.RelativePosition.Y, width))
            .OnPostLayout((handle, _) => paper.Draw(ref handle, _drawTimelineAction));

        paper.Box("prof_tl_gap").Height(4).IsNotInteractable();

        string inspectText = BuildTimelineSelectionSummary(sample);
        paper.Box("prof_tl_inspect").Width(width).Height(InspectorBarH).Padding(6, 6, 0, 0)
            .BackgroundColor(EditorTheme.Neutral200).Rounded(3).IsNotInteractable()
            .Text(inspectText, font).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(EditorTheme.Ink500).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
    }

    private void DrawTimelineCanvasDeferred(Canvas canvas, Rect r)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        float left = (float)r.Min.X;
        float top = (float)r.Min.Y;
        float w = _timelineCanvasW;
        float h = _timelineCanvasH;
        const float RulerH = 20f;
        const float RowH = 17f;
        const float LanePad = 6f;

        float plotX = left + ChartLabelW;
        float plotW = MathF.Max(40f, w - ChartLabelW - 8f);
        float visSpan = 1f / MathF.Max(1f, _timelineZoom);
        float visStart = Math.Clamp(_timelinePan, 0f, MathF.Max(0f, 1f - visSpan));
        float visEnd = visStart + visSpan;

        // Time ruler header
        canvas.RectFilled(left, top, w, RulerH, new Color32(28, 32, 38, 255));
        int tickCount = 6;
        for (int t = 0; t <= tickCount; t++)
        {
            float frac = t / (float)tickCount;
            float tx = plotX + frac * plotW;
            double msVal = (visStart + frac * visSpan) * _timelineFrameSpanMs;
            canvas.RectFilled(tx, top + RulerH - 5f, 1f, h - RulerH + 5f, new Color32(255, 255, 255, 20));
            if (t < tickCount)
            {
                var tl = canvas.CreateLayout($"{msVal:0.00} ms", new TextLayoutSettings
                { Font = font, PixelSize = 10f, LineHeight = 1f, Quality = FontQuality.Normal });
                canvas.DrawLayout(tl, tx + 3f, top + 4f, EditorTheme.InkDim);
            }
        }

        // 16.67ms 60 FPS frame budget line if within view
        float budgetNorm = (float)(16.667 / Math.Max(0.01, _timelineFrameSpanMs));
        if (budgetNorm >= visStart && budgetNorm <= visEnd)
        {
            float bx = plotX + ((budgetNorm - visStart) / visSpan) * plotW;
            canvas.RectFilled(bx, top + RulerH, 1.5f, h - RulerH, new Color32(74, 222, 128, 120));
        }

        float curY = top + RulerH + 2f;
        for (int l = 0; l < _timelineLanes.Count; l++)
        {
            TimelineLane lane = _timelineLanes[l];
            int rows = lane.MaxDepth + 1;
            float laneH = rows * RowH + LanePad;
            if (curY > top + h) break;

            // Lane label & background stripe
            if ((l & 1) == 1)
                canvas.RectFilled(left, curY, w, laneH, new Color32(255, 255, 255, 8));
            var laneLbl = canvas.CreateLayout(lane.Name, new TextLayoutSettings
            { Font = font, PixelSize = EditorTheme.FontSizeSmall, LineHeight = 1f, Quality = FontQuality.Normal });
            canvas.DrawLayout(laneLbl, left + 6f, curY + 4f, lane.IsGpuLane ? EditorTheme.Green400 : EditorTheme.Ink500);

            for (int b = 0; b < lane.Bars.Count; b++)
            {
                TimelineBar bar = lane.Bars[b];
                if (bar.EndNorm < visStart || bar.StartNorm > visEnd) continue;

                float x0 = plotX + MathF.Max(0f, (bar.StartNorm - visStart) / visSpan) * plotW;
                float x1 = plotX + MathF.Min(1f, (bar.EndNorm - visStart) / visSpan) * plotW;
                float bw = MathF.Max(2f, x1 - x0 - 1f);
                float by = curY + 2f + bar.Depth * RowH;

                bool isSel = bar.ScopeIndex == _selectedTimelineIndex;
                Color32 col = FromRgba32(ProfilerCategory.ColorOf(bar.CategoryId), isSel ? (byte)255 : (byte)205);
                canvas.RectFilled(x0, by, bw, RowH - 2f, col);
                if (isSel)
                    canvas.RectFilled(x0, by, bw, 2f, new Color32(255, 255, 255, 255));
                if (bar.GcAllocBytes > 0)
                    canvas.RectFilled(x0, by + RowH - 4f, MathF.Min(bw, 5f), 2f, new Color32(239, 68, 68, 255));

                if (bw >= 38f)
                {
                    string txt = bw >= 120f ? $"{bar.Name} ({bar.DurationMs:0.00}ms)" : bar.Name;
                    int maxChars = Math.Max(3, (int)((bw - 6f) / 5.8f));
                    if (txt.Length > maxChars)
                        txt = txt.Substring(0, Math.Max(1, maxChars - 1)) + "…";
                    var bl = canvas.CreateLayout(txt, new TextLayoutSettings
                    { Font = font, PixelSize = 10f, LineHeight = 1f, Quality = FontQuality.Normal });
                    canvas.DrawLayout(bl, x0 + 3f, by + 2f, Color.White);
                }
            }

            curY += laneH;
            canvas.RectFilled(left, curY, w, 1f, EditorTheme.BorderSoft);
        }

        // Left lane rail divider
        canvas.RectFilled(plotX - 4f, top, 1f, h, EditorTheme.BorderSoft);
    }

    private void PickTimelineBar(float relX, float relY, float width)
    {
        const float RulerH = 20f;
        const float RowH = 17f;
        const float LanePad = 6f;
        float plotX = ChartLabelW;
        float plotW = MathF.Max(40f, width - ChartLabelW - 8f);
        if (relX < plotX || relY < RulerH) return;

        float visSpan = 1f / MathF.Max(1f, _timelineZoom);
        float visStart = Math.Clamp(_timelinePan, 0f, MathF.Max(0f, 1f - visSpan));
        float clickNorm = visStart + ((relX - plotX) / plotW) * visSpan;

        float curY = RulerH + 2f;
        for (int l = 0; l < _timelineLanes.Count; l++)
        {
            TimelineLane lane = _timelineLanes[l];
            float laneH = (lane.MaxDepth + 1) * RowH + LanePad;
            if (relY >= curY && relY < curY + laneH)
            {
                int depth = (int)((relY - curY - 2f) / RowH);
                for (int b = 0; b < lane.Bars.Count; b++)
                {
                    TimelineBar bar = lane.Bars[b];
                    if (bar.Depth == depth && clickNorm >= bar.StartNorm && clickNorm <= MathF.Max(bar.EndNorm, bar.StartNorm + visSpan * 0.004f))
                    {
                        _selectedTimelineIndex = bar.ScopeIndex;
                        return;
                    }
                }
            }
            curY += laneH;
        }
    }

    private string BuildTimelineSelectionSummary(FrameSample sample)
    {
        if (_selectedTimelineIndex != -1)
        {
            for (int l = 0; l < _timelineLanes.Count; l++)
            {
                TimelineLane lane = _timelineLanes[l];
                for (int b = 0; b < lane.Bars.Count; b++)
                {
                    TimelineBar bar = lane.Bars[b];
                    if (bar.ScopeIndex == _selectedTimelineIndex)
                    {
                        string cat = ProfilerCategory.NameOf(bar.CategoryId);
                        string alloc = bar.GcAllocBytes > 0 ? $"  |  GC Alloc: {FormatBytes(bar.GcAllocBytes)}" : "";
                        return $"{bar.Name}  |  Lane: {lane.Name}  |  Category: {cat}  |  Duration: {bar.DurationMs:0.000} ms{alloc}";
                    }
                }
            }
        }
        return $"Timeline span: {_timelineFrameSpanMs:0.00} ms  |  Zoom: {_timelineZoom:0.0}x  |  Lanes: {_timelineLanes.Count}  |  Scroll to zoom, drag to pan, click any bar to inspect";
    }

    // ── View 2: Comprehensive Module Details & Raw Chronological Scopes ─────

    private void DrawModuleDetailsAndRaw(Paper paper, FontFile font, float width, FrameSample s, int frameNumber)
    {
        int slot = (_historyHead - 1 - _selectedOffset + HistoryLength * 2) % HistoryLength;
        ProfilerGpuPassTiming[]? gpuPasses = _gpuPassHistory[slot];
        ProfilerFrames.Entry[]? scopes = _scopeHistory[slot];

        DrawSection(paper, font, $"Frame #{frameNumber} Overview", new[]
        {
            $"CPU {s.FrameMs,7:F2} ms   GPU {(s.GpuFrameMs >= 0 ? $"{s.GpuFrameMs:F2} ms" : "N/A")}   Threads {s.ThreadCount}",
            $"Category CPU   Render {s.CatRenderMs:F2} ms   Scripts {s.CatScriptsMs:F2} ms   Physics {s.CatPhysicsMs:F2} ms   UI {s.CatGuiMs:F2} ms   Editor {s.CatEditorMs:F2} ms",
            $"Memory   Managed Heap {s.HeapMb:F1} MB   Working Set {s.WorkingSetMb:F1} MB   Frame Alloc {FormatBytes(s.GcAllocBytes)}   GC Gen0/1/2: {s.Gen0}/{s.Gen1}/{s.Gen2}",
            $"Rendering   Draws {s.Draws}   ShadowDraws {s.ShadowDraws}   Batches {s.Batches}   Tris {s.Tris:N0}   Verts {s.Verts:N0}   RG Culled/Aliased {s.RenderGraphCulled}/{s.RenderGraphAliased}",
            $"Subsystems   Physics3D Bodies {s.Bodies3D}   Physics2D Bodies {s.Bodies2D}   UI Draws {s.UiDraws}   UI Graphics {s.UiGraphics}   Sprites {s.Sprites}",
        });

        if (gpuPasses != null && gpuPasses.Length > 0)
        {
            string[] passLines = new string[gpuPasses.Length];
            for (int i = 0; i < gpuPasses.Length; i++)
                passLines[i] = $"{gpuPasses[i].Name,-32}  {gpuPasses[i].DurationMs,7:F3} ms";
            DrawSection(paper, font, $"GPU Pass Timings ({gpuPasses.Length})", passLines);
        }

        if (scopes == null || scopes.Length == 0)
        {
            paper.Box("prof_noscopes").Height(18).IsNotInteractable()
                .Text("No raw marker scopes recorded for this frame.", font)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft);
            return;
        }

        paper.Box("prof_scopes_hdr").Height(22).IsNotInteractable()
            .Text($"Raw Scopes ({scopes.Length})", font).TextColor(EditorTheme.AccentText)
            .FontSize(EditorTheme.FontSize).Alignment(PaperTextAlignment.MiddleLeft);

        int shown = Math.Min(scopes.Length, 200);
        for (int i = 0; i < shown; i++)
        {
            ref readonly ProfilerFrames.Entry e = ref scopes[i];
            double ms = (e.EndTicks - e.StartTicks) * _activeMsPerTick;
            string indent = e.Depth switch { 0 => "", 1 => "  ", 2 => "    ", _ => "      " };
            string alloc = e.GcAllocBytes > 0 ? $"  +{FormatBytes(e.GcAllocBytes)}" : "";
            paper.Box("prof_scope" + i).Width(width).Height(17).IsNotInteractable()
                .Text($"[{ResolveThreadName(e.ThreadId)}] {indent}{ResolveMarkerName(e.Id)}  {ms:F3} ms{alloc}", font)
                .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
        }
        if (scopes.Length > shown)
        {
            paper.Box("prof_scope_more").Height(17).IsNotInteractable()
                .Text($"… {scopes.Length - shown} more raw scopes", font)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft);
        }
    }

    // ── Live Readout (When No Historical Frame Selected) ────────────────────

    private void DrawLiveSections(Paper paper, FontFile font, float width)
    {
        _ = width;
        bool isRemoteUdp = _remoteCapture.HasFrame && !_remoteCapture.IsTcpConnected;
        ProfilerTelemetryFrame displayTelemetry = isRemoteUdp ? _remoteCapture.LastFrame : _telemetry;
        var lastRender = RenderStats.Last;

        DrawSection(paper, font, "Process & Memory", new[]
        {
            $"CPU   {FormatCpuMetric(displayTelemetry.ProcessCpuPercent, displayTelemetry.ProcessCpuSource)}",
            $"RAM   {FormatMetric(displayTelemetry.WorkingSetBytes, displayTelemetry.WorkingSetSource)} working set",
            $"Heap  {FormatMetric(displayTelemetry.ManagedHeapBytes, displayTelemetry.ManagedHeapSource)} managed   Frame Alloc {FormatBytes(ProfilerFrames.CompletedSummary.MainThreadAllocBytes)}",
            $"GC    Gen0 {GC.CollectionCount(0)}   Gen1 {GC.CollectionCount(1)}   Gen2 {GC.CollectionCount(2)}   Active Threads {Math.Max(1, ProfilerFrames.CompletedSummary.ThreadCount)}",
        });
        DrawSection(paper, font, "Rendering (RenderStats)", isRemoteUdp ? new[]
        {
            $"Remote UDP frame {displayTelemetry.FrameIndex}",
            "Switch to TCP v2 mode for full pass/scope streaming",
        } : new[]
        {
            $"Frame {lastRender.FrameTimeMs,6:F2} ms   Color {lastRender.ColorPassMs:F2} ms   Shadow {lastRender.ShadowPassMs:F2} ms   PostFX {lastRender.PostFxMs:F2} ms",
            $"Geometry   Draws {lastRender.DrawCalls}   Instanced {lastRender.InstancedDrawCalls}   Batches {lastRender.Batches}   Tris {lastRender.Triangles:N0}   Verts {lastRender.Vertices:N0}",
            $"Culling    Collected {lastRender.RenderablesCollected}   Culled {lastRender.RenderablesCulled}   Drawn {lastRender.RenderablesDrawn}   LOD Hidden {lastRender.LodRenderersHidden}",
            $"Shadows    Draws {lastRender.ShadowDrawCalls}   Passes {lastRender.ShadowPasses} (Cached {lastRender.ShadowPassesCached})   Atlas {lastRender.ShadowAtlasSize}px",
            $"RenderGraph   Executed {lastRender.ExecutedPasses}   Culled {lastRender.CulledGraphPasses}   Aliased Targets {lastRender.RenderGraphAliasedTargets}",
            $"UI    Draws {lastRender.UIDrawCalls}   Graphics {lastRender.ActiveGraphics}",
            $"2D skins   Uploads {lastRender.SpriteSkinUploads}   Vertices {lastRender.SpriteSkinVertices}",
            $"2D effects   Sprite particles {lastRender.SpriteParticles} in {lastRender.SpriteParticleBatches} batches   Ribbons {lastRender.EffectRibbons2D}   Vertices {lastRender.EffectVertices2D}   Normal light groups {lastRender.NormalLightGroups2D}",
            $"2D lights   Visible {lastRender.VisibleLights2D}   Culled {lastRender.CulledLights2D}   Targets {lastRender.LightTargets2D}   Shadow quads {lastRender.ShadowQuads2D} in {lastRender.ShadowBatches2D} batches",
            $"Sprite quads   Instances {lastRender.SpriteInstances}   Batches {lastRender.SpriteBatches}   Draws {lastRender.SpriteDraws}   Instance data {FormatBytes(lastRender.SpriteUploadBytes)}",
            $"Main texture switches   Collected {lastRender.SpriteAtlasSwitches}   Drawn {lastRender.SpriteDrawTextureSwitches}   Resident atlas pages {FormatBytes(lastRender.SpriteAtlasResidentBytes)}",
            $"Batch breaks   Material {lastRender.SpriteBreaks.Material}   Main texture {lastRender.SpriteBreaks.Texture}   Secondary textures {lastRender.SpriteBreaks.SecondaryTextures}   Mask {lastRender.SpriteBreaks.Mask}",
            $"Batch breaks   Object layer {lastRender.SpriteBreaks.Layer}   Rendering layers {lastRender.SpriteBreaks.RenderingLayers}   Sorting {lastRender.SpriteBreaks.Sorting}",
        });
        DrawSection(paper, font, "GPU", isRemoteUdp ? new[]
        {
            FormatGpuMetric(displayTelemetry),
            $"Hardware timestamps: {HasCapability(displayTelemetry.Capabilities, ProfilerTelemetryCapabilities.GpuTimestampQueries)}",
        } : new[]
        {
            _sample.GpuStatus,
            $"Render-thread wait {_sample.RenderThreadWaitMs:F2} ms   Active GPU passes captured: {ProfilerFrames.CompletedSummary.GpuPassCount}",
        });
    }

    private static void DrawSection(Paper paper, FontFile font, string title, string[] lines)
    {
        using (paper.Column("prof_" + title.ToLowerInvariant().Replace(' ', '_')).Height(28 + lines.Length * 18).Padding(0, 8, 0, 0).Enter())
        {
            paper.Box("header").Height(22).Text(title, font).TextColor(EditorTheme.AccentText)
                .FontSize(EditorTheme.FontSize).Alignment(PaperTextAlignment.MiddleLeft);
            for (int i = 0; i < lines.Length; i++)
                paper.Box("line" + i).Height(18).Text(lines[i], font).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
        }
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024f:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024f * 1024f):F1} MB";
        return $"{bytes / (1024f * 1024f * 1024f):F2} GB";
    }

    private static string FormatMetric(long bytes, ProfilerMetricSource source) => source == ProfilerMetricSource.Unavailable
        ? "unavailable"
        : $"{FormatBytes(bytes)} ({source})";

    private static string FormatCpuMetric(float percent, ProfilerMetricSource source) => source == ProfilerMetricSource.Unavailable
        ? "unavailable"
        : $"{percent,6:F1}% ({source})";

    private static string FormatGpuMetric(ProfilerTelemetryFrame frame) => frame.HasGpuFrameTime
        ? $"GPU frame {frame.GpuFrameTimeMs:F2} ms (asynchronous timestamp query)"
        : "GPU execution time unavailable";

    private static bool HasCapability(ProfilerTelemetryCapabilities capabilities,
        ProfilerTelemetryCapabilities capability) => (capabilities & capability) != 0;
}
