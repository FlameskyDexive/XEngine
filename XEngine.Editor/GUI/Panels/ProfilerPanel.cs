// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Profiling;
using XEngine.Runtime.Rendering;
using XEngine.Scribe;
using XEngine.Vector;
using Color = System.Drawing.Color;
using PaperTextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// Multi-module Engine Profiler: toggleable stacked CPU category, GPU pass, Rendering, Memory,
/// and Subsystem chart strips with frame selection, true time-aligned multi-thread Timeline,
/// collapsible sortable Hierarchy with GC Alloc &amp; search, <c>.xprof</c> archive save/load,
/// and remote TCP/ADB/UDP player streaming.
/// </summary>
public sealed partial class ProfilerPanel : DockPanel, IScriptReloadCleanup
{
    [MenuItem("Window/Analysis/Profiler", priority: 20)]
    private static void Open() => EditorApplication.Instance?.OpenPanel(typeof(ProfilerPanel));

    public override string Title => "Profiler";
    public override string Icon => EditorIconBindings.PanelProfiler;
    public override Float2 MinimumSize => new(900f, 216f);

    // ── Incremental paint (Program.ProfilerPaintIncremental) ─────────────────
    private UiPaperSubtreeRegion? _chartPaintRegion;
    private UiPaperSubtreeRegion? _detailPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(8 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(16 * 1024 * 1024);
    private static readonly object s_chartPaintSource = new();
    private readonly Action<Canvas, Rect> _drawChartsAction;
    private float _drawChartWidth;

    /// <summary>A visible Profiler that is recording, showing the live frame, or listening must
    /// keep presenting; a historical inspection with recording off can stay idle.</summary>
    public static bool WantsContinuousPresent { get; set; }

    internal static bool PaintIncremental => Program.ProfilerPaintIncremental;
    internal long ChartRegionCaptures => _chartPaintRegion?.CaptureCount ?? -1;
    internal long DetailRegionCaptures => _detailPaintRegion?.CaptureCount ?? -1;
    internal bool Recording { get => _recording; set => _recording = value; }
    internal int SelectedOffset
    {
        get => _selectedOffset;
        set => _selectedOffset = value < 0 ? -1 : (_historyCount == 0 ? -1 : Math.Min(value, _historyCount - 1));
    }
    internal int ScopeView { get => _scopeView; set => _scopeView = value; }
    internal int HistoryCount => _historyCount;

    public ProfilerPanel()
    {
        _drawChartsAction = DrawChartsDeferred;
        _drawTimelineAction = DrawTimelineCanvasDeferred;
    }

    public void OnScriptReloadCleanup()
    {
        DisposePaintRegions();
        WantsContinuousPresent = false;
        ProfilerFrames.CaptureGpuPassTimings = false;
    }

    private void AttachPaintRegion(Paper paper, ref UiPaperSubtreeRegion? region)
    {
        if (!Program.ProfilerPaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            DisposePaintRegions();
            _paintRegionPaper = paper;
        }
        if (region == null)
        {
            paper.StabilizeFontAtlasBeforeRender = true;
            paper.Canvas.EnableFontAtlasRetirement();
            region = new UiPaperSubtreeRegion(paper, _paintGeometryBudget, _paintAtlasBudget, 512,
                shareHostFonts: true, compareVisualState: true);
        }
        region.Attach(paper.CurrentParent);
    }

    private void DisposePaintRegions()
    {
        _chartPaintRegion?.Dispose(); _chartPaintRegion = null;
        _detailPaintRegion?.Dispose(); _detailPaintRegion = null;
        _paintRegionPaper = null;
    }

    internal void RecordTestSample(float frameMs, int draws, int batches, long tris, float heapMb)
    {
        ref FrameSample dst = ref _history[_historyHead];
        dst = new FrameSample
        {
            FrameIndex = _historyCount + 1,
            FrameMs = frameMs,
            GpuFrameMs = frameMs * 0.5f,
            Draws = draws,
            Batches = batches,
            Tris = tris,
            HeapMb = heapMb,
            WorkingSetMb = heapMb * 2f,
            GcAllocBytes = 0,
            CatRenderMs = frameMs * 0.45f,
            CatScriptsMs = frameMs * 0.30f,
            CatPhysicsMs = frameMs * 0.10f,
            CatGuiMs = frameMs * 0.08f,
            CatOtherMs = frameMs * 0.07f,
        };
        _scopeHistory[_historyHead] = Array.Empty<ProfilerFrames.Entry>();
        _gpuPassHistory[_historyHead] = Array.Empty<ProfilerGpuPassTiming>();
        _historyHead = (_historyHead + 1) % HistoryLength;
        if (_historyCount < HistoryLength) _historyCount++;
    }

    // ── Recorded ring buffer ────────────────────────────────────────────────
    private const int HistoryLength = 300;

    internal struct FrameSample
    {
        public long FrameIndex;
        public long StartTicks;
        public long EndTicks;
        public float FrameMs;
        public float GpuFrameMs;
        public int Draws;
        public int Batches;
        public long Tris;
        public long Verts;
        public int ShadowDraws;
        public int UiDraws;
        public int UiGraphics;
        public int Sprites;
        public int Bodies3D;
        public int Bodies2D;
        public int RenderGraphCulled;
        public int RenderGraphAliased;
        public float HeapMb;
        public float WorkingSetMb;
        public long GcAllocBytes;
        public int Gen0;
        public int Gen1;
        public int Gen2;
        public int ThreadCount;

        // Per-category stacked CPU breakdown (ms)
        public float CatRenderMs;
        public float CatScriptsMs;
        public float CatPhysicsMs;
        public float CatAnimMs;
        public float CatAudioMs;
        public float CatGuiMs;
        public float CatLoadingMs;
        public float CatEditorMs;
        public float CatOtherMs;
    }

    private readonly FrameSample[] _history = new FrameSample[HistoryLength];
    private readonly ProfilerFrames.Entry[]?[] _scopeHistory = new ProfilerFrames.Entry[HistoryLength][];
    private readonly ProfilerGpuPassTiming[]?[] _gpuPassHistory = new ProfilerGpuPassTiming[HistoryLength][];
    private readonly ProfilerFrames.Entry[] _scopeCopyScratch = new ProfilerFrames.Entry[ProfilerFrames.MaxAllThreadsScopesPerFrame];
    private readonly ProfilerGpuPassTiming[] _gpuCopyScratch = new ProfilerGpuPassTiming[ProfilerFrames.MaxGpuPassesPerFrame];
    private readonly float[] _categoryMsScratch = new float[ProfilerCategory.MaxCategories];

    // Loaded archive marker/thread overrides (null when viewing live local session).
    private Dictionary<int, string>? _archiveMarkerNames;
    private Dictionary<int, string>? _archiveThreadNames;
    private double _activeMsPerTick = ProfilerFrames.MsPerTick;

    private int _historyHead;
    private int _historyCount;
    private bool _recording = true;
    private bool _clearOnPlay = true;
    private bool _gpuPassTimings = true;
    private bool _wasPlaying;
    private int _lastFrameTimeIndex = -1;
    private long _lastCompletedProfilerFrame = -1;

    /// <summary>Frames back from the newest recorded sample; -1 = live (no selection).</summary>
    private int _selectedOffset = -1;

    // ── Module chart toggles ────────────────────────────────────────────────
    [Flags]
    private enum ModuleFlags : byte
    {
        Cpu = 1 << 0,
        Gpu = 1 << 1,
        Rendering = 1 << 2,
        Memory = 1 << 3,
        Subsystems = 1 << 4,
    }

    private ModuleFlags _visibleModules = ModuleFlags.Cpu | ModuleFlags.Gpu | ModuleFlags.Rendering | ModuleFlags.Memory;

    // ── Selected-frame view state ───────────────────────────────────────────
    private int _scopeView;          // 0 = Hierarchy, 1 = Timeline, 2 = Module Details & Raw
    private int _builtSlot = -1;
    private long _builtFrameIndex = -1;
    private string _searchFilter = string.Empty;
    private int _sortColumn = 1;     // 0=Name, 1=TotalMs, 2=SelfMs, 3=Calls, 4=GcAlloc
    private bool _sortDescending = true;
    private readonly HashSet<string> _collapsedPaths = new(StringComparer.Ordinal);
    private string _builtSearch = string.Empty;
    private int _builtSortColumn = -1;
    private bool _builtSortDesc = true;

    // Timeline interaction state
    private float _timelineZoom = 1f;
    private float _timelinePan;      // normalized [0..1] left edge of visible window
    private int _selectedTimelineIndex = -1;
    private readonly Action<Canvas, Rect> _drawTimelineAction;
    private float _timelineCanvasW;
    private float _timelineCanvasH;

    private ProfilerSample _sample;
    private ProfilerTelemetryFrame _telemetry;
    private readonly EditorProfilerCapture _remoteCapture = new();
    private string _remoteHost = "127.0.0.1";
    private string _listenPort = "49495";
    private bool _useTcpMode = true;
    private string _captureStatus = "Local Editor";
    private string _archiveStatus = string.Empty;

    private const float ToolbarH = 26f;
    private const float ModuleBarH = 22f;
    private const float ChartH = 66f;
    private const float ChartLabelW = 104f;

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        using var profilerScope = EditorProfiler.BeginCpuScope("Profiler");

        ProfilerFrames.CaptureGpuPassTimings = _recording && _gpuPassTimings;
        _sample = EditorProfiler.SampleNow();
        _telemetry = EditorProfiler.SampleTelemetryNow();

        PollRemoteTransport();
        RecordFrameIfNew();
        WantsContinuousPresent = _recording || _selectedOffset < 0 || _remoteCapture.IsListening;

        using (paper.Column("prof_root").Size(width, height).Padding(6, 6, 6, 6).Clip().Enter())
        {
            float contentW = width - 12f;
            DrawToolbar(paper, font, contentW);
            paper.Box("prof_tb_gap1").Height(3).IsNotInteractable();
            DrawModuleBar(paper, font, contentW);

            bool showSlowFrame = FrameStutterDiagnostics.Count > 0;
            if (showSlowFrame)
            {
                var slow = FrameStutterDiagnostics.Get();
                string script = slow.Script != null && slow.ScriptMilliseconds >= 1
                    ? $"    {slow.Script}  {slow.ScriptMilliseconds:0.0} ms" : string.Empty;
                paper.Box("prof_slow").Width(contentW).Height(18).Clip().IsNotInteractable()
                    .Text($"Slow CPU frame #{slow.Frame}    {slow.CpuMilliseconds:0.0} ms    {slow.Operation}  {slow.SelfMilliseconds:0.0} ms self{script}", font)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Amber400);
            }
            paper.Box("prof_tb_gap2").Height(3).IsNotInteractable();

            float chartsH = ChartRowsHeight();
            using (paper.Box("prof_charts_paint").Width(contentW).Height(chartsH).Enter())
            {
                AttachPaintRegion(paper, ref _chartPaintRegion);
                DrawCharts(paper, font, contentW);
            }
            paper.Box("prof_chart_gap").Height(5).IsNotInteractable();

            FrameSample selectedSample = default;
            int selectedFrame = 0;
            bool selected = _selectedOffset >= 0 && TryGetSample(_selectedOffset, out selectedSample, out selectedFrame);
            if (selected)
            {
                int slot = (_historyHead - 1 - _selectedOffset + HistoryLength * 2) % HistoryLength;
                EnsureScopeViews(slot);
                DrawScopeViewHeader(paper, font, contentW, selectedSample, selectedFrame);
                paper.Box("prof_tabs_gap").Height(3).IsNotInteractable();
            }

            float used = ToolbarH + 3 + ModuleBarH + 3 + chartsH + 5
                + (selected ? 27f : 0f) + (showSlowFrame ? 18f : 0f);
            float detailsH = MathF.Max(60f, height - 12f - used);
            using (paper.Column("prof_details_paint").Size(contentW, detailsH).Enter())
            {
                AttachPaintRegion(paper, ref _detailPaintRegion);
                if (selected && _scopeView == 1)
                {
                    // Timeline manages its own interactive zoomed canvas without ScrollView clipping its drag.
                    DrawMultiThreadTimeline(paper, font, contentW, detailsH, selectedSample);
                }
                else
                {
                    Origami.ScrollView(paper, "prof_details", contentW, detailsH).Body(() =>
                    {
                        if (selected)
                            DrawSelectedFrameDetails(paper, font, contentW - 12f, selectedSample, selectedFrame);
                        else
                            DrawLiveSections(paper, font, contentW - 12f);
                    });
                }
            }
        }
    }

    // ── Recording & Remote Ingestion ────────────────────────────────────────

    private void PollRemoteTransport()
    {
        if (_remoteCapture.IsTcpConnected)
        {
            while (_remoteCapture.TryPollTcpFrame(out ProfilerCapturedFrame rf))
            {
                _captureStatus = $"TCP {_remoteCapture.RemoteTargetName}";
                _archiveMarkerNames = null;
                _archiveThreadNames = null;
                _activeMsPerTick = _remoteCapture.RemoteStopwatchFrequency > 0
                    ? 1000.0 / _remoteCapture.RemoteStopwatchFrequency
                    : ProfilerFrames.MsPerTick;
                IngestCapturedFrame(rf);
            }
        }
        else if (_remoteCapture.Poll())
        {
            ProfilerTelemetryFrame tf = _remoteCapture.LastFrame;
            _captureStatus = $"UDP {tf.Target}";
            if (_recording)
            {
                _history[_historyHead] = new FrameSample
                {
                    FrameIndex = (long)tf.FrameIndex,
                    FrameMs = tf.ProcessCpuPercent > 0 ? tf.ProcessCpuPercent * 0.1667f : 16.67f,
                    GpuFrameMs = tf.HasGpuFrameTime ? tf.GpuFrameTimeMs : -1f,
                    HeapMb = tf.ManagedHeapBytes / (1024f * 1024f),
                    WorkingSetMb = tf.WorkingSetBytes / (1024f * 1024f),
                    ThreadCount = 1,
                };
                _scopeHistory[_historyHead] = Array.Empty<ProfilerFrames.Entry>();
                _gpuPassHistory[_historyHead] = Array.Empty<ProfilerGpuPassTiming>();
                _historyHead = (_historyHead + 1) % HistoryLength;
                if (_historyCount < HistoryLength) _historyCount++;
            }
        }
    }

    private void RecordFrameIfNew()
    {
        bool playing = Runtime.Application.IsPlaying;
        if (playing && !_wasPlaying && _clearOnPlay)
            ClearHistory();
        _wasPlaying = playing;

        if (!_recording || _remoteCapture.IsTcpConnected) return;

        int frameIndex = RenderStats.FrameTimeIndex;
        long completedProf = ProfilerFrames.CompletedFrameIndex;
        if (frameIndex == _lastFrameTimeIndex && completedProf == _lastCompletedProfilerFrame)
            return;
        _lastFrameTimeIndex = frameIndex;
        _lastCompletedProfilerFrame = completedProf;

        EditorApplication.Instance?.RequestContinuousRedraw(this);

        _archiveMarkerNames = null;
        _archiveThreadNames = null;
        _activeMsPerTick = ProfilerFrames.MsPerTick;

        var last = RenderStats.Last;
        float[] ring = RenderStats.FrameTimeHistory;
        int newest = (frameIndex - 1 + ring.Length) % ring.Length;
        var summary = ProfilerFrames.CompletedSummary;
        ProfilerFrames.CopyCompletedCategoryMs(_categoryMsScratch);

        long heap = GC.GetTotalMemory(false);
        float renderMs = _categoryMsScratch[ProfilerCategory.Render.Id] + _categoryMsScratch[ProfilerCategory.Lighting.Id];
        float scriptsMs = _categoryMsScratch[ProfilerCategory.Scripts.Id];
        float physicsMs = _categoryMsScratch[ProfilerCategory.Physics.Id];
        float animMs = _categoryMsScratch[ProfilerCategory.Animation.Id];
        float audioMs = _categoryMsScratch[ProfilerCategory.Audio.Id];
        float guiMs = _categoryMsScratch[ProfilerCategory.Gui.Id];
        float loadingMs = _categoryMsScratch[ProfilerCategory.Loading.Id];
        float editorMs = _categoryMsScratch[ProfilerCategory.Editor.Id];
        float otherMs = _categoryMsScratch[ProfilerCategory.Vfx.Id]
            + _categoryMsScratch[ProfilerCategory.Memory.Id]
            + _categoryMsScratch[ProfilerCategory.Internal.Id]
            + _categoryMsScratch[ProfilerCategory.Network.Id]
            + _categoryMsScratch[ProfilerCategory.Input.Id]
            + _categoryMsScratch[ProfilerCategory.Other.Id];

        float wallMs = summary.EndTicks > summary.StartTicks
            ? (float)((summary.EndTicks - summary.StartTicks) * ProfilerFrames.MsPerTick)
            : ring[newest];
        float frameMs = ring[newest] > 0.001f ? ring[newest] : wallMs;

        _history[_historyHead] = new FrameSample
        {
            FrameIndex = summary.FrameIndex >= 0 ? summary.FrameIndex : _historyCount + 1,
            StartTicks = summary.StartTicks,
            EndTicks = summary.EndTicks,
            FrameMs = frameMs,
            GpuFrameMs = summary.GpuFrameTimeMs,
            Draws = last.DrawCalls,
            Batches = last.Batches,
            Tris = last.Triangles,
            Verts = last.Vertices,
            ShadowDraws = last.ShadowDrawCalls,
            UiDraws = last.UIDrawCalls,
            UiGraphics = last.ActiveGraphics,
            Sprites = last.SpriteDraws,
            Bodies3D = (int)ProfilerCounters.GetCompletedLong(ProfilerCounters.FindId("Physics3D.Bodies")),
            Bodies2D = (int)ProfilerCounters.GetCompletedLong(ProfilerCounters.FindId("Physics2D.Bodies")),
            RenderGraphCulled = last.CulledGraphPasses,
            RenderGraphAliased = last.RenderGraphAliasedTargets,
            HeapMb = heap / (1024f * 1024f),
            WorkingSetMb = _sample.WorkingSetBytes / (1024f * 1024f),
            GcAllocBytes = summary.MainThreadAllocBytes,
            Gen0 = summary.Gen0Collections,
            Gen1 = summary.Gen1Collections,
            Gen2 = summary.Gen2Collections,
            ThreadCount = Math.Max(1, summary.ThreadCount),
            CatRenderMs = renderMs,
            CatScriptsMs = scriptsMs,
            CatPhysicsMs = physicsMs,
            CatAnimMs = animMs,
            CatAudioMs = audioMs,
            CatGuiMs = guiMs,
            CatLoadingMs = loadingMs,
            CatEditorMs = editorMs,
            CatOtherMs = otherMs,
        };

        int sc = ProfilerFrames.CopyCompletedFrameAllThreads(_scopeCopyScratch, out _, out _);
        if (sc > 0)
        {
            var copy = new ProfilerFrames.Entry[sc];
            Array.Copy(_scopeCopyScratch, copy, sc);
            _scopeHistory[_historyHead] = copy;
        }
        else
        {
            _scopeHistory[_historyHead] = Array.Empty<ProfilerFrames.Entry>();
        }

        int gc = ProfilerFrames.CopyCompletedGpuTimings(_gpuCopyScratch);
        if (gc > 0)
        {
            var gcopy = new ProfilerGpuPassTiming[gc];
            Array.Copy(_gpuCopyScratch, gcopy, gc);
            _gpuPassHistory[_historyHead] = gcopy;
        }
        else
        {
            _gpuPassHistory[_historyHead] = Array.Empty<ProfilerGpuPassTiming>();
        }

        _historyHead = (_historyHead + 1) % HistoryLength;
        if (_historyCount < HistoryLength) _historyCount++;
    }

    private void IngestCapturedFrame(ProfilerCapturedFrame rf)
    {
        float otherMs = 0f;
        for (int c = 0; c < ProfilerCategory.MaxCategories && c < rf.CategoryMs.Length; c++)
        {
            if (c != ProfilerCategory.Render.Id && c != ProfilerCategory.Lighting.Id
                && c != ProfilerCategory.Scripts.Id && c != ProfilerCategory.Physics.Id
                && c != ProfilerCategory.Animation.Id && c != ProfilerCategory.Audio.Id
                && c != ProfilerCategory.Gui.Id && c != ProfilerCategory.Loading.Id
                && c != ProfilerCategory.Editor.Id)
                otherMs += rf.CategoryMs[c];
        }

        _history[_historyHead] = new FrameSample
        {
            FrameIndex = rf.FrameIndex,
            StartTicks = rf.StartTicks,
            EndTicks = rf.EndTicks,
            FrameMs = rf.CpuFrameMs,
            GpuFrameMs = rf.GpuFrameMs,
            Draws = rf.DrawCalls,
            Batches = rf.Batches,
            Tris = rf.Triangles,
            Verts = rf.Vertices,
            ShadowDraws = rf.ShadowDrawCalls,
            UiDraws = rf.UIDrawCalls,
            Bodies3D = rf.ActiveBodies3D,
            Bodies2D = rf.ActiveBodies2D,
            HeapMb = rf.ManagedHeapBytes / (1024f * 1024f),
            WorkingSetMb = rf.WorkingSetBytes / (1024f * 1024f),
            GcAllocBytes = rf.MainThreadAllocBytes,
            Gen0 = rf.Gen0Collections,
            Gen1 = rf.Gen1Collections,
            Gen2 = rf.Gen2Collections,
            ThreadCount = 1,
            CatRenderMs = rf.CategoryMs[ProfilerCategory.Render.Id] + rf.CategoryMs[ProfilerCategory.Lighting.Id],
            CatScriptsMs = rf.CategoryMs[ProfilerCategory.Scripts.Id],
            CatPhysicsMs = rf.CategoryMs[ProfilerCategory.Physics.Id],
            CatAnimMs = rf.CategoryMs[ProfilerCategory.Animation.Id],
            CatAudioMs = rf.CategoryMs[ProfilerCategory.Audio.Id],
            CatGuiMs = rf.CategoryMs[ProfilerCategory.Gui.Id],
            CatLoadingMs = rf.CategoryMs[ProfilerCategory.Loading.Id],
            CatEditorMs = rf.CategoryMs[ProfilerCategory.Editor.Id],
            CatOtherMs = otherMs,
        };
        _scopeHistory[_historyHead] = rf.Scopes ?? Array.Empty<ProfilerFrames.Entry>();
        _gpuPassHistory[_historyHead] = rf.GpuPasses ?? Array.Empty<ProfilerGpuPassTiming>();
        _historyHead = (_historyHead + 1) % HistoryLength;
        if (_historyCount < HistoryLength) _historyCount++;
    }

    private void ClearHistory()
    {
        FrameStutterDiagnostics.Clear();
        _historyHead = 0;
        _historyCount = 0;
        _selectedOffset = -1;
        _builtSlot = -1;
        _archiveMarkerNames = null;
        _archiveThreadNames = null;
        _archiveStatus = string.Empty;
    }

    internal bool TryGetSample(int offset, out FrameSample sample, out int frameNumber)
    {
        sample = default;
        frameNumber = 0;
        if (offset < 0 || offset >= _historyCount) return false;
        int index = (_historyHead - 1 - offset + HistoryLength * 2) % HistoryLength;
        sample = _history[index];
        frameNumber = _historyCount - offset;
        return true;
    }

    internal string ResolveMarkerName(int id)
    {
        if (_archiveMarkerNames != null && _archiveMarkerNames.TryGetValue(id, out string? n))
            return n;
        if (_remoteCapture.IsTcpConnected)
            return _remoteCapture.ResolveRemoteMarkerName(id);
        return ProfilerFrames.NameOf(id);
    }

    internal string ResolveThreadName(int threadId)
    {
        if (_archiveThreadNames != null && _archiveThreadNames.TryGetValue(threadId, out string? n))
            return n;
        if (_remoteCapture.IsTcpConnected)
            return _remoteCapture.ResolveRemoteThreadName(threadId);
        return ProfilerFrames.GetThreadName(threadId);
    }

    // ── .xprof Archive Save / Load ──────────────────────────────────────────

    internal ProfilerCaptureSession BuildArchiveSession()
    {
        var session = new ProfilerCaptureSession
        {
            TargetName = _captureStatus,
            StopwatchFrequency = Stopwatch.Frequency,
        };

        int interned = ProfilerFrames.InternedCount;
        for (int id = 0; id < interned; id++)
            session.Markers.Add(new ProfilerCapturedMarker(id, ProfilerFrames.NameOf(id), ProfilerFrames.CategoryOf(id)));
        ProfilerFrames.CopyThreads(session.Threads);

        // Export oldest -> newest
        for (int offset = _historyCount - 1; offset >= 0; offset--)
        {
            int slot = (_historyHead - 1 - offset + HistoryLength * 2) % HistoryLength;
            ref readonly FrameSample s = ref _history[slot];
            var cf = new ProfilerCapturedFrame
            {
                FrameIndex = s.FrameIndex,
                StartTicks = s.StartTicks,
                EndTicks = s.EndTicks,
                CpuFrameMs = s.FrameMs,
                GpuFrameMs = s.GpuFrameMs,
                MainThreadAllocBytes = s.GcAllocBytes,
                WorkingSetBytes = (long)(s.WorkingSetMb * 1024f * 1024f),
                ManagedHeapBytes = (long)(s.HeapMb * 1024f * 1024f),
                Gen0Collections = s.Gen0,
                Gen1Collections = s.Gen1,
                Gen2Collections = s.Gen2,
                DrawCalls = s.Draws,
                Batches = s.Batches,
                Triangles = s.Tris,
                Vertices = s.Verts,
                ShadowDrawCalls = s.ShadowDraws,
                UIDrawCalls = s.UiDraws,
                ActiveBodies3D = s.Bodies3D,
                ActiveBodies2D = s.Bodies2D,
                Scopes = _scopeHistory[slot] ?? Array.Empty<ProfilerFrames.Entry>(),
                GpuPasses = _gpuPassHistory[slot] ?? Array.Empty<ProfilerGpuPassTiming>(),
            };
            cf.CategoryMs[ProfilerCategory.Render.Id] = s.CatRenderMs;
            cf.CategoryMs[ProfilerCategory.Scripts.Id] = s.CatScriptsMs;
            cf.CategoryMs[ProfilerCategory.Physics.Id] = s.CatPhysicsMs;
            cf.CategoryMs[ProfilerCategory.Animation.Id] = s.CatAnimMs;
            cf.CategoryMs[ProfilerCategory.Audio.Id] = s.CatAudioMs;
            cf.CategoryMs[ProfilerCategory.Gui.Id] = s.CatGuiMs;
            cf.CategoryMs[ProfilerCategory.Loading.Id] = s.CatLoadingMs;
            cf.CategoryMs[ProfilerCategory.Editor.Id] = s.CatEditorMs;
            cf.CategoryMs[ProfilerCategory.Other.Id] = s.CatOtherMs;
            session.Frames.Add(cf);
        }
        return session;
    }

    internal void LoadArchiveSession(ProfilerCaptureSession session)
    {
        ClearHistory();
        _recording = false;
        _captureStatus = $"Loaded: {session.TargetName}";
        _activeMsPerTick = session.StopwatchFrequency > 0 ? 1000.0 / session.StopwatchFrequency : ProfilerFrames.MsPerTick;

        _archiveMarkerNames = new Dictionary<int, string>(session.Markers.Count);
        for (int i = 0; i < session.Markers.Count; i++)
            _archiveMarkerNames[session.Markers[i].Id] = session.Markers[i].Name;

        _archiveThreadNames = new Dictionary<int, string>(session.Threads.Count);
        for (int i = 0; i < session.Threads.Count; i++)
            _archiveThreadNames[session.Threads[i].ThreadId] = session.Threads[i].Name;

        int start = Math.Max(0, session.Frames.Count - HistoryLength);
        for (int i = start; i < session.Frames.Count; i++)
            IngestCapturedFrame(session.Frames[i]);

        if (_historyCount > 0)
            _selectedOffset = 0;
    }

    private string DefaultCapturePath()
    {
        string root = Project.Current?.RootPath ?? Directory.GetCurrentDirectory();
        return Path.Combine(root, "Temp", "ProfilerCapture.xprof");
    }

    private void SaveCaptureToDisk()
    {
        if (_historyCount == 0)
        {
            _archiveStatus = "Nothing to save";
            return;
        }
        try
        {
            string path = DefaultCapturePath();
            ProfilerCaptureArchive.Save(path, BuildArchiveSession());
            _archiveStatus = $"Saved {Path.GetFileName(path)} ({_historyCount}f)";
        }
        catch (Exception ex)
        {
            _archiveStatus = $"Save failed: {ex.Message}";
        }
    }

    private void LoadCaptureFromDisk()
    {
        try
        {
            string path = DefaultCapturePath();
            if (!File.Exists(path))
            {
                _archiveStatus = "No saved capture found";
                return;
            }
            ProfilerCaptureSession loaded = ProfilerCaptureArchive.Load(path);
            LoadArchiveSession(loaded);
            _archiveStatus = $"Loaded {loaded.Frames.Count}f";
        }
        catch (Exception ex)
        {
            _archiveStatus = $"Load failed: {ex.Message}";
        }
    }

    // ── Toolbar & Module Toggle Strip ───────────────────────────────────────

    private void DrawToolbar(Paper paper, FontFile font, float width)
    {
        using (paper.Row("prof_tb").Width(width).Height(ToolbarH).RowBetween(4).Enter())
        {
            var rec = Origami.IconButton(paper, "prof_rec", EditorIcons.Circle_I,
                () => _recording = !_recording).Style(ButtonStyle.Ghost).Tooltip("Toggle Recording");
            if (_recording) rec.Danger();
            rec.Show();

            Origami.Button(paper, "prof_clear", "Clear", ClearHistory).Height(22).Show();

            var cop = Origami.Button(paper, "prof_clear_play", "Clear on Play",
                () => _clearOnPlay = !_clearOnPlay).Height(22);
            if (_clearOnPlay) cop.Primary();
            cop.Show();

            var gpuBtn = Origami.Button(paper, "prof_gpu_pass", "GPU",
                () => _gpuPassTimings = !_gpuPassTimings).Height(22).Tooltip("Capture Per-Pass GPU Timings");
            if (_gpuPassTimings) gpuBtn.Primary();
            gpuBtn.Show();

            Origami.Button(paper, "prof_save", "Save", SaveCaptureToDisk).Height(22)
                .Tooltip("Save capture to Temp/ProfilerCapture.xprof").Show();
            Origami.Button(paper, "prof_load", "Load", LoadCaptureFromDisk).Height(22)
                .Tooltip("Load Temp/ProfilerCapture.xprof").Show();

            paper.Box("prof_tb_div").Width(1).Height(18)
                .Margin(2, 2, UnitValue.StretchOne, UnitValue.StretchOne)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            Origami.IconButton(paper, "prof_prev", EditorIcons.CaretLeft_I, () =>
            {
                if (_historyCount == 0) return;
                _selectedOffset = _selectedOffset < 0 ? 0 : Math.Min(_selectedOffset + 1, _historyCount - 1);
            }).Style(ButtonStyle.Ghost).Show();

            string frameLabel = _selectedOffset >= 0 && TryGetSample(_selectedOffset, out _, out int fn)
                ? $"Frame {fn}/{_historyCount}"
                : $"Live ({_historyCount})";
            paper.Box("prof_frame_lbl").Width(92).Height(ToolbarH).IsNotInteractable()
                .Text(frameLabel, font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleCenter);

            Origami.IconButton(paper, "prof_next", EditorIcons.CaretRight_I, () =>
            {
                if (_selectedOffset > 0) _selectedOffset--;
                else _selectedOffset = -1;
            }).Style(ButtonStyle.Ghost).Show();

            Origami.Button(paper, "prof_current", "Current", () => _selectedOffset = -1).Height(22).Show();

            paper.Box("prof_tb_sp");

            // Remote Transport (TCP v2 / ADB / UDP v1)
            Origami.Button(paper, "prof_proto", _useTcpMode ? "TCP" : "UDP",
                () => _useTcpMode = !_useTcpMode).Height(22).Width(38).Tooltip("Switch Remote Protocol (TCP v2 / UDP v1)").Show();
            if (_useTcpMode)
                Origami.TextField(paper, "prof_capture_host", _remoteHost, v => _remoteHost = v).Width(86).Show();
            Origami.TextField(paper, "prof_capture_port", _listenPort, value => _listenPort = value).Width(54).Show();
            string icon = _remoteCapture.IsListening ? EditorIcons.Stop : EditorIcons.Play;
            Origami.Button(paper, "prof_capture_toggle", icon, ToggleCapture).Width(24).Height(22)
                .Tooltip(_useTcpMode ? "Connect to Remote Player (TCP)" : "Listen for Remote Player (UDP)").Show();
            if (_useTcpMode)
            {
                Origami.Button(paper, "prof_adb", "ADB", () =>
                {
                    if (int.TryParse(_listenPort, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p > 0)
                    {
                        EditorProfilerCapture.TrySetupAdbForward(p, p, out string msg);
                        _captureStatus = msg;
                    }
                }).Height(22).Width(38).Tooltip("Run adb forward tcp:<port> tcp:<port>").Show();
            }

            string statusTxt = string.IsNullOrEmpty(_archiveStatus) ? _captureStatus : _archiveStatus;
            paper.Box("prof_capture_status").Width(120).Height(ToolbarH).IsNotInteractable()
                .Text(statusTxt, font).TextColor(EditorTheme.InkDim)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleRight).TextTruncate();
        }
    }

    private void DrawModuleBar(Paper paper, FontFile font, float width)
    {
        using (paper.Row("prof_mod_bar").Width(width).Height(ModuleBarH).RowBetween(4).Enter())
        {
            paper.Box("prof_mod_lbl").Width(54).Height(ModuleBarH).IsNotInteractable()
                .Text("Modules:", font).TextColor(EditorTheme.InkDim)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft);

            DrawModuleToggle(paper, "prof_m_cpu", "CPU", ModuleFlags.Cpu);
            DrawModuleToggle(paper, "prof_m_gpu", "GPU", ModuleFlags.Gpu);
            DrawModuleToggle(paper, "prof_m_ren", "Rendering", ModuleFlags.Rendering);
            DrawModuleToggle(paper, "prof_m_mem", "Memory", ModuleFlags.Memory);
            DrawModuleToggle(paper, "prof_m_sub", "Physics / UI", ModuleFlags.Subsystems);

            paper.Box("prof_mod_sp");

            // Category legend dots for CPU stacked chart
            DrawLegendChip(paper, font, "lg_ren", "Render", ProfilerCategory.Render, 54);
            DrawLegendChip(paper, font, "lg_scr", "Scripts", ProfilerCategory.Scripts, 54);
            DrawLegendChip(paper, font, "lg_phy", "Physics", ProfilerCategory.Physics, 56);
            DrawLegendChip(paper, font, "lg_ui", "UI", ProfilerCategory.Gui, 30);
            DrawLegendChip(paper, font, "lg_ed", "Editor", ProfilerCategory.Editor, 50);
        }
    }

    private void DrawModuleToggle(Paper paper, string id, string label, ModuleFlags flag)
    {
        bool active = (_visibleModules & flag) != 0;
        var btn = Origami.Button(paper, id, label, () =>
        {
            ModuleFlags next = _visibleModules ^ flag;
            if (next != 0) _visibleModules = next; // Always keep at least one chart visible
        }).Height(20);
        if (active) btn.Primary();
        btn.Show();
    }

    private static void DrawLegendChip(Paper paper, FontFile font, string id, string label, ProfilerCategory category, float chipWidth)
    {
        Color dotColor = FromRgba(category.ColorRgba);
        using (paper.Row(id).Width(chipWidth).Height(ModuleBarH).RowBetween(4).Enter())
        {
            paper.Box(id + "_dot").Width(8).Height(8)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                .BackgroundColor(dotColor).Rounded(2).IsNotInteractable();
            paper.Box(id + "_t").Width(UnitValue.StretchOne).Height(ModuleBarH).IsNotInteractable()
                .Text(label, font).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Alignment(PaperTextAlignment.MiddleLeft);
        }
    }

    internal static Color FromRgba(uint rgba, byte? alphaOverride = null) =>
        Color.FromArgb(alphaOverride ?? (int)(rgba & 0xFF), (int)((rgba >> 24) & 0xFF), (int)((rgba >> 16) & 0xFF), (int)((rgba >> 8) & 0xFF));

    internal static Color32 FromRgba32(uint rgba, byte alpha = 255) =>
        new((byte)((rgba >> 24) & 0xFF), (byte)((rgba >> 16) & 0xFF), (byte)((rgba >> 8) & 0xFF), alpha);

    public override void OnClosed()
    {
        OnScriptReloadCleanup();
        _remoteCapture.Dispose();
    }

    private void ToggleCapture()
    {
        if (_remoteCapture.IsListening)
        {
            _remoteCapture.Stop();
            _captureStatus = "Local Editor";
            return;
        }

        if (!int.TryParse(_listenPort, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535)
        {
            _captureStatus = "Invalid port";
            return;
        }

        if (_useTcpMode)
        {
            _captureStatus = _remoteCapture.TryConnectTcp(_remoteHost, port)
                ? $"TCP {_remoteHost}:{port}"
                : $"TCP connect failed ({_remoteHost}:{port})";
        }
        else
        {
            _captureStatus = _remoteCapture.TryStart(port)
                ? $"Listening UDP {port}"
                : $"UDP bind failed ({port})";
        }
    }

    public override bool SerializeState(JsonObject state)
    {
        state["listenPort"] = _listenPort;
        state["remoteHost"] = _remoteHost;
        state["useTcpMode"] = _useTcpMode;
        state["clearOnPlay"] = _clearOnPlay;
        state["recording"] = _recording;
        state["gpuPassTimings"] = _gpuPassTimings;
        state["scopeView"] = _scopeView;
        state["visibleModules"] = (int)_visibleModules;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        _listenPort = state["listenPort"]?.GetValue<string>() ?? _listenPort;
        _remoteHost = state["remoteHost"]?.GetValue<string>() ?? _remoteHost;
        _useTcpMode = state["useTcpMode"]?.GetValue<bool>() ?? _useTcpMode;
        _clearOnPlay = state["clearOnPlay"]?.GetValue<bool>() ?? _clearOnPlay;
        _recording = state["recording"]?.GetValue<bool>() ?? _recording;
        _gpuPassTimings = state["gpuPassTimings"]?.GetValue<bool>() ?? _gpuPassTimings;
        if (state["scopeView"]?.GetValue<int>() is int scope && scope is >= 0 and <= 2)
            _scopeView = scope;
        if (state["visibleModules"]?.GetValue<int>() is int mods && mods > 0)
            _visibleModules = (ModuleFlags)mods;
    }
}
