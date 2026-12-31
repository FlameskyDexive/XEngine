using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;

using XEngine.Editor.Core;
using XEngine.Editor.Build;
using XEngine.Editor.GUI;
using XEngine.Editor.Utils;
using static XEngine.Editor.GUI.EditorGUI;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Scribe;
using XEngine.Vector;

using Color = System.Drawing.Color;
using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

public class ConsolePanel : DockPanel, IScriptReloadCleanup
{
    [MenuItem("Window/General/Console", priority: 0)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(ConsolePanel));

    public override string Title => Loc.Get("panel.console");
    public override string Icon => EditorIconBindings.PanelConsole;
    public override float HeaderWidth => 28f;

    public override void OnHeaderContent(Paper paper, float width, float height)
        => EditorToolbar.IconButton(paper, "con_opts", EditorIcons.EllipsisVertical_I,
            () => Origami.ContextMenuAtPointer(BuildOptionsMenu), height: height).Rounding(0).Show();

    private const int MaxMessages = 500;
    private static OrigamiConsoleStyle Chrome => EditorTheme.ConsoleChrome;
    private static float RowFontSize => Chrome.RowFontSize;
    private static FontFile? s_consoleMonoFont;
    private static bool s_consoleMonoFontLoaded;
    private int _logLineCount = 2;
    internal sealed record RowLayoutCache(TextLayout[] Layouts, string Time, DebugStackTrace? Trace);
    private readonly Dictionary<long, RowLayoutCache> _rowLayouts = new();
    private readonly HashSet<long> _liveRowIds = new();
    private readonly List<long> _expiredRowIds = new();
    private FontFile? _rowLayoutFont;
    private Canvas? _rowLayoutCanvas;
    private float _rowLayoutScale;
    private int _rowLayoutLines;
    private bool _rowLayoutTime;

    // Same formula as ConsoleWindow.RowHeight, using the actual XEngine font metrics.
    // The installed Unity GUIStyle's resolved lineHeight remains a separate reference gate.
    internal static float LogLineHeight(FontFile font)
        => MathF.Max(1f, MathF.Round((font.Ascent - font.Descent + font.Linegap) * font.ScaleForSize(RowFontSize)));
    internal float LogRowHeight(FontFile font)
        => (_logLineCount > 1 ? MathF.Max(32f, _logLineCount * LogLineHeight(font)) : LogLineHeight(font)) + 6f;

    internal void SetLogLineCount(int count) => _logLineCount = Math.Clamp(count, 1, 10);

    /// <summary>Console's Mono option uses Unity 7's bundled Roboto Mono face.</summary>
    internal static FontFile? ConsoleMonoFont => GetConsoleMonoFont();

    private static FontFile? GetConsoleMonoFont()
    {
        if (s_consoleMonoFontLoaded) return s_consoleMonoFont ?? EditorTheme.FontMono;
        s_consoleMonoFontLoaded = true;
        using var stream = EditorApplication.GetEmbeddedResource("ConsoleRobotoMono-Regular.ttf");
        if (stream is not null)
            s_consoleMonoFont = new FontFile(stream, FontSizeMode.Em);
        return s_consoleMonoFont ?? EditorTheme.FontMono;
    }

    // ── Incremental paint (Program.ConsolePaintIncremental) ─────────────────────────────
    // Two compared subtree regions sharing one geometry/atlas budget pair: the message list
    // (already one custom-painted box; its painter now declares an exact dependency key so the
    // region can tell a settled list from a changed one) and the detail pane. The toolbar stays on
    // the host: its counts change with every log and its chips animate on hover. Regions are
    // recreated when the panel changes host Paper and released on close / before a script reload.
    private UiPaperSubtreeRegion? _listPaintRegion;
    private UiPaperSubtreeRegion? _detailPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(8 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(16 * 1024 * 1024);
    private static readonly object s_rowPaintSource = new();
    /// <summary>Advances whenever the filtered list is rebuilt (new log, filter, search, collapse,
    /// clear); together with the visible slice, selection and hover row it forms the row painter's key.</summary>
    private uint _listVersion;
    // Per-frame inputs of the cached row painter, stored in fields so the deferred draw needs no closure.
    private readonly Action<Canvas, Rect> _drawRowsAction;
    private Paper? _drawPaper;
    private FontFile? _drawFont;
    private float _drawRowH;
    private int _drawFirst, _drawLast, _drawHoverRow;

    internal static bool PaintIncremental => Program.ConsolePaintIncremental;
    internal long ListRegionCaptures => _listPaintRegion?.CaptureCount ?? -1;
    internal long DetailRegionCaptures => _detailPaintRegion?.CaptureCount ?? -1;
    internal uint ListVersion => _listVersion;
    internal int RowsPainted => _drawLast >= _drawFirst ? _drawLast - _drawFirst + 1 : 0;

    public void OnScriptReloadCleanup()
    {
        _listPaintRegion?.Dispose(); _listPaintRegion = null;
        _detailPaintRegion?.Dispose(); _detailPaintRegion = null;
        _paintRegionPaper = null;
        _drawPaper = null; _drawFont = null;
        _rowLayouts.Clear(); _rowLayoutFont = null; _rowLayoutCanvas = null;
        _detailDocument = null; _detailShownLinks = null;
    }

    public override void OnClosed() => OnScriptReloadCleanup();

    /// <summary>Attach (creating on demand) one of the panel's paint regions to the current parent.
    /// No-op unless the incremental flag is set and the renderer can paint to a separate layer.</summary>
    private void AttachPaintRegion(Paper paper, ref UiPaperSubtreeRegion? region)
    {
        if (!Program.ConsolePaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            _listPaintRegion?.Dispose(); _listPaintRegion = null;
            _detailPaintRegion?.Dispose(); _detailPaintRegion = null;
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

    private static readonly List<LogEntry> _messages = new();
    /// <summary>Guards _messages / count fields: Debug.OnLog fires from any thread (asset loader,
    /// render thread, MCP server) while the UI thread iterates in RebuildFilteredList/DrawMessages.
    /// Without the lock, List.Add during iteration throws ArgumentOutOfRangeException (the
    /// "dragging the scene view crashes the editor" bug).</summary>
    private static readonly object _messagesLock = new();
    private static bool _subscribed;
    /// <summary>Advances on every mutation of the shared store (append, adjacent merge, eviction,
    /// clear). Read under the lock or as a plain trigger value; it only has to differ, not be exact.</summary>
    private static int s_storeVersion;
    private static long s_nextEntryId;
    private static int s_infoCount;
    private static int s_warnCount;
    private static int s_errCount;
    private readonly record struct CollapsedGroupKey(string Message, LogSeverity Severity);
    private static long s_nextCollapsedGroupGeneration;
    // Count live store entries (not occurrences) in each Collapse group. The generation ends
    // immediately when its last entry is evicted, even if the editor has not redrawn yet.
    private static readonly Dictionary<CollapsedGroupKey, (long Generation, int LiveEntries)> s_liveCollapsedGroups = new();

    // Settings
    private bool _showTime = true;
    private bool _useMonospaceFont;
    private bool _collapse; // default off, matching Unity's Console

    /// <summary>Height of the detail pane at the bottom of the panel, dragged by its splitter.</summary>
    private float _detailHeight = -1f; // negative uses Unity's initial 70/30 split until resized
    private static float MinDetailHeight => Chrome.MinDetailHeight;
    private static float MinListHeight => Chrome.MinListHeight;
    private static float SplitterSize => Chrome.SplitterSize;

    /// <summary>Text last handed to the detail pane's text area, to detect a change of selected log.</summary>
    private string _detailShownText = "";

    /// <summary>
    /// Pause play mode as soon as an error is logged, so the frame that produced it can be inspected.
    /// Static (and applied from the shared log handler) so it works regardless of which Console tab —
    /// or none at all — is currently visible.
    /// </summary>
    private static bool _errorPause;

    /// <summary>Wipe the log when play mode starts, like Unity's "Clear on Play".</summary>
    private static bool _clearOnPlay = true;
    // Keep the new policies off for preexisting layouts so updating XEngine does not silently
    // remove logs on builds or recompiles. Values are shared by all Console tabs and persisted.
    private static bool _clearOnBuild;
    private static bool _clearOnRecompile;

    // Filters
    private bool _showInfo = true;
    private bool _showWarnings = true;
    private bool _showErrors = true;
    private string _searchText = "";
    private int _searchFocusId;
    private bool _searchFocusTransferRequested;

    // Cached filtered list (rebuilt when messages or filters change). Per-instance: each Console
    // tab has its own filter settings/selection, so the cache derived from them must be per-instance
    // too - a shared static cache lets two open tabs stomp each other's filtered view and selection.
    private int _lastMessageCount;
    private int _lastFilterHash;
    private bool _lastCollapseState;
    // Like Unity's Console, a new log follows the tail only while this panel was already at the
    // bottom. Snapshot the store tail separately from the filtered-list trigger so filter edits do
    // not look like new logs, and tail Count covers adjacent-message aggregation.
    private bool _hasObservedStoreTail;
    private int _lastObservedStoreVersion;
    private long _lastObservedTailId;
    private int _lastObservedTailCount;
    private bool _wasAtBottom;
    private readonly List<int> _filteredIndices = new();
    // Parallel to _filteredIndices. In expanded mode the ordinal is the stable insertion ordinal
    // within an aggregated LogEntry: oldest=0, and each append adds Count-1. Visible rows are
    // emitted newest-to-oldest (Count-1..0), so a newly appended repeat moves old selections but
    // never changes their identities. Unity confirms each visible row can be selected separately;
    // stable occurrence ordinals are the XEngine adaptation for its aggregated Count storage.
    private readonly List<ConsoleRowKey> _filteredRowKeys = new();
    // One identity per retained store slot, not per expanded repeat row (store is capped at500).
    private readonly long[] _filteredStoreIds = new long[MaxMessages];
    private int _selectedFilteredIndex = -1;
    private readonly HashSet<ConsoleRowKey> _selectedRows = new();
    private readonly List<ConsoleRowKey> _expiredSelections = new();
    private ConsoleRowKey? _selectionAnchor;
    private ConsoleRowKey? _activeDetailRow;
    private uint _selectionRevision;
    private uint _activeDetailRevision;
    private readonly Dictionary<long, int> _liveOccurrenceCounts = new();
    private (bool, bool, bool, bool) _selectionView = (true, true, true, false);

    private readonly record struct ConsoleRowKey(long EntryId, int Occurrence, CollapsedGroupKey? Group, long GroupGeneration);

    // Collapse-mode grouping: per visible row, the total occurrence count across the whole store
    // (not just adjacent repeats) and its lazily built badge layout. Rebuilt with the filter list.
    private readonly List<int> _collapsedCounts = new();
    private readonly List<TextLayout?> _collapsedCountLayouts = new();
    private readonly Dictionary<(string, LogSeverity), int> _collapseRowByKey = new();

    /// <summary>How much of the stack trace the detail pane shows (Unity's Stack Trace setting).</summary>
    internal enum StackTraceLevel : byte { None, ScriptOnly, Full }
    private StackTraceLevel _stackTraceLevel = StackTraceLevel.Full;

    internal struct LogEntry
    {
        public long Id;
        public string Message;
        public string FullMessage;
        public LogSeverity Severity;
        public string TimeString;
        public int Count;
        public long GroupGeneration;
        public DebugStackTrace? StackTrace;

        // Cached text layouts, built lazily on first draw and reused every frame.
        public TextLayout? NameLayout;
        public TextLayout? MessageLayout;
        public TextLayout? TimeLayout;
        public TextLayout? CountLayout;
        public TextLayout? SourceLayout;
        public TextLayout? StackLayout;
    }

    public ConsolePanel()
    {
        EnsureSubscribed();
        _drawRowsAction = DrawRowsDeferred;
    }

    /// <summary>Subscribe the shared log store to Debug.OnLog if not already. Safe to call before any
    /// ConsolePanel is opened - the status-bar footer relies on this to show logs regardless.</summary>
    public static void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;
        // Idempotent on purpose: an assembly load without a matching unload (REPL eval, partial
        // reload) runs the [OnAssemblyLoad] hook while the old subscription is still attached, and
        // a second handler makes every log count twice.
        Debug.OnLog -= OnLogMessage;
        Debug.OnLog += OnLogMessage;
    }

    /// <summary>
    /// Hot-reload: <c>Debug.ClearLogSubscribers</c> nulls <c>Debug.OnLog</c> (so script-bound
    /// subscribers cannot pin the collectible ALC), which also drops this panel's subscription.
    /// Without resubscribing here the console and the status-bar footer go permanently silent
    /// after the first successful hot-reload.
    /// </summary>
    [OnAssemblyLoad]
    static void ResubscribeAfterReload()
    {
        _subscribed = false;
        EnsureSubscribed();
    }

    // ---- Status-bar footer accessors (read-only view of the shared log store) ----

    /// <summary>Icon + color for a log severity, matching the console rows.</summary>
    public static (IOrigamiIcon icon, Color color) SeverityStyle(LogSeverity severity)
    {
        var (icon, color, _) = LevelOf(severity);
        return (icon, color);
    }

    /// <summary>Total Info / Warning / Error counts (including collapsed repeats).</summary>
    public static (int info, int warn, int err) LogCounts() => (s_infoCount, s_warnCount, s_errCount);

    private static void AddToCounts(LogSeverity severity, int delta)
    {
        if (severity == LogSeverity.Warning) s_warnCount += delta;
        else if (severity is LogSeverity.Error or LogSeverity.Exception) s_errCount += delta;
        else s_infoCount += delta;
    }

    private static void ResetCounts()
    {
        s_infoCount = 0;
        s_warnCount = 0;
        s_errCount = 0;
    }

    /// <summary>The most recent log entry (message, source class, collapse count), or null if none.</summary>
    public static (LogSeverity severity, string message, string? source, int count)? LastLog()
    {
        lock (_messagesLock)
        {
            if (_messages.Count == 0) return null;
            var m = _messages[^1];
            return (m.Severity, m.Message, SourceOf(m), m.Count);
        }
    }

    private static void OnLogMessage(string message, DebugStackTrace? stackTrace, LogSeverity severity)
    {
        string firstLine = message.Contains('\n') ? message.Split('\n')[0] : message;

        lock (_messagesLock)
        {
            if (_messages.Count > 0)
            {
                var last = _messages[^1];
                if (last.FullMessage == message && last.Severity == severity)
                {
                    last.Count += 1;
                    last.TimeString = DateTime.Now.ToString("HH:mm:ss");
                    last.StackTrace = stackTrace ?? last.StackTrace;
                    last.TimeLayout = null;
                    last.CountLayout = null;
                    _messages[^1] = last;
                    AddToCounts(severity, 1);
                    s_storeVersion++;
                    goto AfterStore;
                }
            }

            s_storeVersion++;
            var groupKey = new CollapsedGroupKey(message, severity);
            if (s_liveCollapsedGroups.TryGetValue(groupKey, out var groupState))
            {
                groupState.LiveEntries++;
                s_liveCollapsedGroups[groupKey] = groupState;
            }
            else
            {
                groupState = (++s_nextCollapsedGroupGeneration, 1);
                s_liveCollapsedGroups[groupKey] = groupState;
            }
            _messages.Add(new LogEntry
            {
                Id = ++s_nextEntryId,
                Message = firstLine,
                FullMessage = message,
                Severity = severity,
                GroupGeneration = groupState.Generation,
                TimeString = DateTime.Now.ToString("HH:mm:ss"),
                Count = 1,
                StackTrace = stackTrace,
            });
            AddToCounts(severity, 1);

            while (_messages.Count > MaxMessages)
            {
                var removed = _messages[0];
                AddToCounts(removed.Severity, -removed.Count);
                var removedGroup = new CollapsedGroupKey(removed.FullMessage, removed.Severity);
                if (s_liveCollapsedGroups.TryGetValue(removedGroup, out var removedGroupState)
                    && removedGroupState.Generation == removed.GroupGeneration)
                {
                    removedGroupState.LiveEntries--;
                    if (removedGroupState.LiveEntries <= 0) s_liveCollapsedGroups.Remove(removedGroup);
                    else s_liveCollapsedGroups[removedGroup] = removedGroupState;
                }
                _messages.RemoveAt(0);
            }
        }

        AfterStore:
        if (_errorPause && severity is LogSeverity.Error or LogSeverity.Exception
            && Application.IsPlaying && !Application.IsPaused)
            Application.IsPaused = true;
    }

    /// <summary>Called when play mode starts so "Clear on Play" can wipe the previous run's logs.</summary>
    public static void OnEnterPlayMode()
    {
        if (!_clearOnPlay) return;
        ClearMessageStore();
    }

    /// <summary>Clear before a player build starts, leaving subsequent build diagnostics visible.</summary>
    internal static void OnPlayerBuildStarted()
    {
        if (_clearOnBuild) ClearMessageStore();
    }

    /// <summary>Clear before ordinary script compilation, but preserve logs while a player build is active.</summary>
    [OnScriptCompile]
    private static void OnScriptCompileStarted()
    {
        if (!_clearOnRecompile || PlayerBuildLifecycle.IsPlayerBuildInProgress) return;
        ClearMessageStore();
    }

    private static void ClearMessageStore()
    {
        lock (_messagesLock)
        {
            _messages.Clear();
            s_liveCollapsedGroups.Clear();
            ResetCounts();
            s_storeVersion++;
        }
    }

    // ================================================================
    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        using var profilerScope = EditorProfiler.BeginCpuScope("Console");

        using (paper.Column("con_root").Size(width, height).Enter())
        {
            float toolbarHeight = Chrome.ToolbarHeight;
            FontFile rowFont = _useMonospaceFont && GetConsoleMonoFont() is { } monoFont ? monoFont : font;

            // The detail pane is always present (empty until a log is picked) so the list doesn't
            // jump around as the selection changes, and it never squeezes the list below a usable size.
            float available = MathF.Max(0f, height - toolbarHeight - SplitterSize);
            float detailHeight = Math.Clamp(_detailHeight < 0f ? available * .3f : _detailHeight, MinDetailHeight,
                MathF.Max(MinDetailHeight, available - MinListHeight));
            float listHeight = MathF.Max(0f, available - detailHeight);

            DrawToolbar(paper, font, width);
            DrawMessages(paper, font, rowFont, width, listHeight);
            DrawDetailSplitter(paper, width, available);
            DrawDetail(paper, rowFont, width, detailHeight);
        }
    }

    /// <summary>Drag handle between the log list and the detail pane. Dragging down shrinks the pane.</summary>
    private void DrawDetailSplitter(Paper paper, float width, float available)
        => paper.Box("con_detail_split").Width(width).Height(SplitterSize)
            .BackgroundColor(Chrome.Splitter)
            .Hovered.BackgroundColor(Chrome.SplitterHover).End()
            .Cursor(PaperCursor.ResizeVertical)
            .OnDragging(e => _detailHeight = Math.Clamp((_detailHeight < 0f ? available * .3f : _detailHeight) - (float)e.Delta.Y,
                MinDetailHeight, MathF.Max(MinDetailHeight, available - MinListHeight)));

    // ================================================================
    //  Toolbar
    // ================================================================
    private void DrawToolbar(Paper paper, FontFile font, float width)
    {
        _searchFocusTransferRequested = false;
        var (infoCount, warnCount, errCount) = LogCounts();
        string clear = Loc.Get("console.clear");
        string collapse = Loc.Get("console.collapse");
        string errorPause = Loc.Get("console.error_pause");
        string infoText = ToolbarCountText(infoCount);
        string warningText = ToolbarCountText(warnCount);
        string errorText = ToolbarCountText(errCount);
        float clearWidth = ToolbarTextWidth(paper, font, clear);
        float collapseWidth = ToolbarTextWidth(paper, font, collapse);
        float errorPauseWidth = ToolbarTextWidth(paper, font, errorPause);
        float infoWidth = ToolbarCountWidth(paper, font, infoText);
        float warningWidth = ToolbarCountWidth(paper, font, warningText);
        float errorWidth = ToolbarCountWidth(paper, font, errorText);
        float sourceWidth = Chrome.SourceWidth;
        float clearMenuWidth = Chrome.ClearMenuWidth;
        // Unity's Console hides the optional controls at 420 logical pixels and below.
        float fixedWidth = clearWidth + clearMenuWidth + collapseWidth + errorPauseWidth + sourceWidth
            + infoWidth + warningWidth + errorWidth + Chrome.ControlGap * 2f;
        bool showExtraControls = width > Chrome.NarrowWidth && width >= fixedWidth + Chrome.SearchMinWidth;
        float searchWidth = showExtraControls ? Math.Clamp(width - fixedWidth, Chrome.SearchMinWidth, Chrome.SearchMaxWidth) : 0f;

        using (paper.Column("con_tb_col").Height(Chrome.ToolbarHeight).BackgroundColor(Chrome.ToolbarBackground).Enter())
        {
            using (paper.Row("con_tb").Width(width).Height(Chrome.ControlHeight)
                .Padding(Chrome.ToolbarPadding, Chrome.ToolbarPadding, 0, 0).Clip().Enter())
            {
                ToolbarTextButton(paper, font, "con_clear", clear, clearWidth, false,
                    () => ClearMessagesAndReleaseFocus(paper));
                EditorToolbar.IconButton(paper, "con_clear_opts", EditorIcons.CaretDown_I,
                    () => Origami.ContextMenuAtPointer(BuildClearMenu)).Width(clearMenuWidth).Rounding(0).Show();
                ToolbarTextButton(paper, font, "con_collapse", collapse, collapseWidth, _collapse, () => _collapse = !_collapse);
                if (showExtraControls)
                {
                    ToolbarTextButton(paper, font, "con_errpause", errorPause, errorPauseWidth, _errorPause, () => _errorPause = !_errorPause);
                    ToolbarSourceIndicator(paper, font, sourceWidth);
                }

                paper.Box("con_sp").Width(UnitValue.StretchOne).IsNotInteractable();

                if (showExtraControls)
                    using (paper.Row("con_search_wrap").Width(searchWidth).Height(EditorToolbar.SearchHeight).Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                    {
                        EditorToolbar.Search(paper, "con_search", _searchText, v => _searchText = v,
                                searchWidth, Loc.Get("console.filter"))
                            .FocusTarget(handle => _searchFocusId = handle.Data.ID).Show();
                        if (paper.IsElementFocused(_searchFocusId))
                        {
                            // Unity's Console Escape clears the active query and moves focus to
                            // the log list so the next key navigates rows instead of editing text.
                            if (paper.IsKeyPressed(PaperKey.Escape))
                            {
                                _searchText = string.Empty;
                                _searchFocusTransferRequested = true;
                            }
                            else if (paper.IsKeyPressedOrRepeating(PaperKey.Up)
                                || paper.IsKeyPressedOrRepeating(PaperKey.Down))
                            {
                                _searchFocusTransferRequested = true;
                            }
                        }
                    }

                LevelChip(paper, font, "con_info", 0, infoCount > 0, infoText, infoWidth, _showInfo, () => _showInfo = !_showInfo);
                LevelChip(paper, font, "con_warn", 1, warnCount > 0, warningText, warningWidth, _showWarnings, () => _showWarnings = !_showWarnings);
                LevelChip(paper, font, "con_err", 2, errCount > 0, errorText, errorWidth, _showErrors, () => _showErrors = !_showErrors);
            }
            paper.Box("con_tb_div").Height(1).BackgroundColor(Chrome.ToolbarDivider).IsNotInteractable();
        }
    }

    private static float ToolbarTextWidth(Paper paper, FontFile font, string text)
        => MathF.Ceiling((float)paper.MeasureText(text, Chrome.ToolbarFontSize, font, 0).X) + Chrome.ToolbarTextPadding;

    private static float ToolbarCountWidth(Paper paper, FontFile font, string text)
        => MathF.Max(30f, MathF.Ceiling((float)paper.MeasureText(text, Chrome.ToolbarFontSize, font, 0).X) + 21f);

    private static string ToolbarCountText(int count) => count > 999 ? "999+" : count.ToString();

    private void BuildClearMenu(ContextBuilder menu)
    {
        menu.Toggle(Loc.Get("console.clear_on_play"), () => _clearOnPlay = !_clearOnPlay, () => _clearOnPlay);
        menu.Toggle(Loc.Get("console.clear_on_build"), () => _clearOnBuild = !_clearOnBuild, () => _clearOnBuild);
        menu.Toggle(Loc.Get("console.clear_on_recompile"), () => _clearOnRecompile = !_clearOnRecompile,
            () => _clearOnRecompile);
    }

    // The editor currently has no player-connection target model, so do not present a
    // non-functional dropdown. Keep the only supported source visible as a passive indicator.
    private static void ToolbarSourceIndicator(Paper paper, FontFile font, float width)
    {
        paper.Box("con_source").Width(width).Height(Chrome.ControlHeight).Padding(4, 2, 0, 0)
            .Text("Editor", font).FontSize(Chrome.ToolbarFontSize).TextColor(EditorTheme.Ink300)
            .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
    }

    private static void ToolbarTextButton(Paper paper, FontFile font, string id, string text,
        float width, bool active, Action onClick)
    {
        paper.Box(id).Width(width).Height(Chrome.ControlHeight)
            .BackgroundColor(active ? Chrome.ToolbarActive : Color.Transparent)
            .Hovered.BackgroundColor(active ? Chrome.ToolbarActive : Chrome.ToolbarHover).End()
            .Text(text, font).TextColor(EditorTheme.Ink300).FontSize(Chrome.ToolbarFontSize)
            .Alignment(TextAlignment.MiddleCenter).OnClick(_ => onClick());
    }

    // Flat severity filters retain their individual toggle state and counts.
    private static void LevelChip(Paper p, FontFile font, string id, int severity, bool hasMessages,
        string count, float width, bool on, Action onClick)
    {
        var (icon, iconColor) = EditorConsoleIcons.Get(severity, hasMessages);
        Color ic = on ? iconColor : Color.FromArgb(Chrome.DisabledIconAlpha, iconColor.R, iconColor.G, iconColor.B);

        using (p.Row(id).Width(width).Height(Chrome.ControlHeight).Padding(2, 2, 0, 0).RowBetween(Chrome.ControlGap)
            .BackgroundColor(on ? Chrome.ToolbarActive : Color.Transparent)
            .Hovered.BackgroundColor(on ? Chrome.ToolbarActive : Chrome.ToolbarHover).End()
            .OnClick(_ => onClick())
            .Enter())
        {
            p.Box(id + "_i").Width(Chrome.SmallIconSize).Height(Chrome.ControlHeight).IsNotInteractable()
                .Icon(p, icon, ic, size: Chrome.SmallIconSize);
            p.Box(id + "_c").Width(UnitValue.Stretch()).Height(Chrome.ControlHeight).IsNotInteractable()
                .Text(count, font).TextColor(on ? EditorTheme.Ink300 : EditorTheme.InkFaint)
                .FontSize(Chrome.ToolbarFontSize).Alignment(TextAlignment.MiddleLeft);
        }
    }

    private void ClearMessages()
    {
        ClearMessageStore();
        _filteredIndices.Clear();
        _filteredRowKeys.Clear();
        ResetSelection();
        _listVersion++;
    }

    private void ClearMessagesAndReleaseFocus(Paper paper)
    {
        ClearMessages();
        // Unity's Console sets GUIUtility.keyboardControl to zero after Clear.
        paper.ClearFocus();
    }

    private void BuildOptionsMenu(ContextBuilder menu)
    {
        // Retain XEngine's settings when the optional toolbar controls are hidden.
        menu.Toggle(Loc.Get("console.error_pause"), () => _errorPause = !_errorPause, () => _errorPause);
        menu.Separator();
        menu.Submenu(Loc.Get("console.log_tests"), sub =>
        {
            sub.Item(Loc.Get("console.log"), () => Debug.Log("This is a Normal Log."))
                .Item(Loc.Get("console.log_warning"), () => Debug.LogWarning("This is a Warning Log."))
                .Item(Loc.Get("console.log_error"), () => Debug.LogError("This is an Error Log."))
                .Item(Loc.Get("console.log_success"), () => Debug.LogSuccess("This is a Success Log."));
        }, EditorIcons.Flask);
        menu.Separator();
        menu.Header(Loc.Get("console.display"));
        menu.Toggle(Loc.Get("console.show_time"), () => _showTime = !_showTime, () => _showTime);
        menu.Submenu(Loc.Get("console.log_entry"), sub =>
        {
            for (int i = 1; i <= 10; i++)
            {
                int count = i;
                sub.Toggle(string.Format(CultureInfo.CurrentCulture,
                    Loc.Get(count == 1 ? "console.one_line" : "console.lines"), count),
                    () => SetLogLineCount(count), () => _logLineCount == count);
            }
        });
        if (GetConsoleMonoFont() is not null)
            menu.Toggle(Loc.Get("console.use_monospace_font"), () => _useMonospaceFont = !_useMonospaceFont,
                () => _useMonospaceFont);
        menu.Separator();
        menu.Header(Loc.Get("console.stack_trace"));
        menu.Toggle(Loc.Get("console.stack_none"), () => _stackTraceLevel = StackTraceLevel.None,
            () => _stackTraceLevel == StackTraceLevel.None);
        menu.Toggle(Loc.Get("console.stack_script"), () => _stackTraceLevel = StackTraceLevel.ScriptOnly,
            () => _stackTraceLevel == StackTraceLevel.ScriptOnly);
        menu.Toggle(Loc.Get("console.stack_full"), () => _stackTraceLevel = StackTraceLevel.Full,
            () => _stackTraceLevel == StackTraceLevel.Full);
    }

    // ================================================================
    //  Message list
    // ================================================================
    // Rows aren't individual elements: the whole list is one fixed-height box that only paints the
    // visible slice, drawing cached TextLayouts straight to the canvas so 500 messages stay cheap.
    private void DrawMessages(Paper paper, FontFile font, FontFile rowFont, float width, float height)
    {
        int storeVersion;
        int storeCount;
        int totalSeverityCount;
        long tailId = 0;
        int tailCount = 0;
        lock (_messagesLock)
        {
            storeVersion = s_storeVersion;
            storeCount = _messages.Count;
            totalSeverityCount = s_infoCount + s_warnCount + s_errCount;
            if (storeCount > 0)
            {
                var tail = _messages[^1];
                tailId = tail.Id;
                tailCount = tail.Count;
            }
        }

        bool appendedToStoreTail = _hasObservedStoreTail
            && storeVersion != _lastObservedStoreVersion
            && storeCount > 0
            && (tailId != _lastObservedTailId || tailCount > _lastObservedTailCount);
        _hasObservedStoreTail = true;
        _lastObservedStoreVersion = storeVersion;
        _lastObservedTailId = tailId;
        _lastObservedTailCount = tailCount;

        // The store version folds every mutation that leaves _messages.Count unchanged into the
        // rebuild trigger: adjacent-merge increments, and a full store (MaxMessages) where each new
        // log evicts the oldest so the count and often the per-severity totals stay the same while
        // every index shifts. Without it the filtered list went stale exactly when the log was busiest.
        int filterHash = HashCode.Combine(_showInfo, _showWarnings, _showErrors, _searchText,
            totalSeverityCount, storeVersion);
        if (_lastMessageCount != storeCount || _lastFilterHash != filterHash || _lastCollapseState != _collapse)
        {
            _lastMessageCount = storeCount;
            _lastFilterHash = filterHash;
            _lastCollapseState = _collapse;
            RebuildFilteredList();
        }

        int count = _filteredIndices.Count;
        bool searchNoResults = count == 0 && !string.IsNullOrEmpty(_searchText);
        float rowH = LogRowHeight(rowFont);
        float scale = paper.Canvas.LogicalToPixel(1f);
        if (!ReferenceEquals(_rowLayoutFont, rowFont) || !ReferenceEquals(_rowLayoutCanvas, paper.Canvas) || _rowLayoutScale != scale
            || _rowLayoutLines != _logLineCount || _rowLayoutTime != _showTime)
        {
            _rowLayouts.Clear();
            for (int i = 0; i < _collapsedCountLayouts.Count; i++) _collapsedCountLayouts[i] = null;
            _rowLayoutFont = rowFont; _rowLayoutScale = scale;
            _rowLayoutCanvas = paper.Canvas;
            _rowLayoutLines = _logLineCount; _rowLayoutTime = _showTime;
        }
        _drawPaper = paper; _drawFont = rowFont; _drawRowH = rowH;
        _drawFirst = 0; _drawLast = -1; _drawHoverRow = -1;

        // The list is the panel's first paint region; the empty-state label and the scrollbar are
        // part of it, so a settled list (no new log, no hover, no scroll) re-declares nothing.
        float scrollY = 0f;
        var listBody = paper.Column("con_list_paint_body").Size(width, height).TabIndex(0)
            .OnKeyPressed(e => HandleMessageListKey(paper, e, height, rowH, () => scrollY));
        if (_searchFocusTransferRequested)
        {
            _searchFocusTransferRequested = false;
            paper.SetFocus(listBody._handle);
        }
        using var listBodyScope = listBody.Enter();
        AttachPaintRegion(paper, ref _listPaintRegion);

        if (appendedToStoreTail && _wasAtBottom)
            Origami.ScrollTo("con_msgs", new Float2(0f, float.MaxValue));

        // Unity's Console keeps a user's chosen scroll position stable, and follows new logs only
        // when the previous target was already at the bottom. Console scrolling is immediate so
        // this check observes the actual target (not an easing animation still in flight).
        Origami.ScrollView(paper, "con_msgs", width, height).ForceScrollbar().SmoothScroll(false)
            .ContentHeight(searchNoResults ? height : count * rowH).Body(viewport =>
        {
            scrollY = viewport.ScrollY;
            float maxScrollY = MathF.Max(0f, count * rowH - viewport.Height);
            _wasAtBottom = viewport.ScrollY >= maxScrollY - 1f;

            if (count == 0)
            {
                // Unity only fills an empty list when an active query produced no results.
                // An empty unfiltered Console remains a blank log surface.
                if (searchNoResults)
                    paper.Box("con_empty").Size(viewport.Width, viewport.Height)
                        .Text("No results for \"" + _searchText + "\"", font)
                        .TextColor(Chrome.EmptyText).FontSize(Chrome.EmptyFontSize)
                        .Wrap(XEngine.Scribe.TextWrapMode.Wrap)
                        .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
                return;
            }

            paper.Box("con_content").Width(width - 12).Height(count * rowH).Clip()
                .OnClick(0, (_, e) =>
                {
                    int row = (int)((float)e.RelativePosition.Y / rowH);
                    if (row < 0 || row >= _filteredIndices.Count) return;
                    bool control = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
                    bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
                    SelectFilteredRow(row, control, shift);
                })
                .OnDoubleClick(e =>
                {
                    // Unity opens the source of the top stack frame on double-click.
                    int row = (int)((float)e.RelativePosition.Y / rowH);
                    if (row < 0 || row >= _filteredIndices.Count) return;
                    if (!TryGetFilteredEntry(row, out var entry)) return;
                    if (FirstFrameWithFile(entry) is { } sourceFrame)
                        OpenStackFrame(sourceFrame);
                })
                .OnRightClick(0, (_, e) =>
                {
                    int row = (int)((float)e.RelativePosition.Y / rowH);
                    if (row < 0 || row >= _filteredIndices.Count) return;
                    SelectRightClickedRow(row);
                    if (!TryGetFilteredEntry(row, out var entry)) return;
                    DebugStackFrame? src = FirstFrameWithFile(entry);
                    Origami.ContextMenuAtPointer(menu =>
                    {
                        menu.Item(Loc.Get("console.copy_details"), () => paper.SetClipboard(DetailText(entry)));
                        if (src is { } target)
                        {
                            menu.Item(Loc.Get("console.open_source"), () => OpenStackFrame(target));
                            menu.Item(Loc.Get("project.show_in_explorer"),
                                () => EditorUtils.OpenFileSystemPath(target.FileName!));
                        }
                    });
                })
                .OnPostLayout(this, static (self, handle, contentRect) => self.OnRowsLaidOut(handle, contentRect));

            // Ctrl+A selects every currently visible row (including expanded repeat occurrences).
            // Ctrl+C writes their messages in visible row order, without stack traces.
            bool controlDown = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
            if ((paper.IsParentHovered || paper.IsParentFocusWithin) && !paper.WantsCaptureKeyboard
                && !ShortcutManager.IsRebinding)
            {
                if (controlDown && paper.IsKeyPressed(PaperKey.A)) SelectAllFilteredRows();
                else if (controlDown && paper.IsKeyPressed(PaperKey.C)) CopySelectedVisibleMessages(paper);
            }
        });
    }

    private void HandleMessageListKey(Paper paper, XEngine.PaperUI.Events.KeyEvent e,
        float viewportHeight, float rowHeight, Func<float> getScrollY)
    {
        int count = _filteredRowKeys.Count;
        if (count == 0) return;

        float scrollY = getScrollY();
        float safeRowHeight = Math.Max(1f, rowHeight);
        int pageRows = Math.Max(1, (int)MathF.Ceiling((scrollY % safeRowHeight + viewportHeight) / safeRowHeight) - 1);
        int selected = (uint)_selectedFilteredIndex < (uint)count ? _selectedFilteredIndex : -1;
        int next;
        switch (e.Key)
        {
            // Unity's ListViewGUI keeps arrow navigation bounded and treats an unselected list's
            // first Up/Down as row zero. Home/End and PageUp/PageDown are handled by the same list.
            case PaperKey.Up: next = Math.Max(0, selected - 1); break;
            case PaperKey.Down: next = Math.Clamp(selected + 1, 0, count - 1); break;
            case PaperKey.Home: next = 0; break;
            case PaperKey.End: next = count - 1; break;
            case PaperKey.PageUp: next = Math.Max(0, selected - pageRows); break;
            case PaperKey.PageDown: next = Math.Min(count - 1, selected + pageRows); break;
            default: return;
        }

        bool control = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        SelectFilteredRow(next, control, shift);

        float rowTop = next * rowHeight;
        float rowBottom = rowTop + rowHeight;
        float targetY = rowTop < scrollY ? rowTop
            : rowBottom > scrollY + viewportHeight ? rowBottom - viewportHeight : scrollY;
        if (targetY != scrollY) Origami.ScrollTo("con_msgs", new Float2(0f, targetY));
    }

    /// <summary>
    /// Post-layout of the list's content box: computes the visible slice and the hovered row from
    /// the laid-out rectangle and registers the row painter. In incremental mode the draw declares
    /// its exact inputs (store/filter version, slice, selection, hover, display options, palette
    /// and row font) so the compared region keeps the cached list while none of them change; the
    /// legacy path registers the same painter as an opaque draw.
    /// </summary>
    private void OnRowsLaidOut(ElementHandle handle, Rect contentRect)
    {
        var paper = _drawPaper!;
        float rowH = _drawRowH;
        int count = _filteredIndices.Count;
        var container = paper.GetElementData(handle.Data.ParentIndex);
        var clip = paper.GetElementData(container.ParentIndex);
        float contentTop = (float)contentRect.Min.Y;
        _drawFirst = Math.Max(0, (int)(((float)clip.LayoutRect.Min.Y - contentTop) / rowH) - 1);
        _drawLast = Math.Min(count - 1, (int)(((float)clip.LayoutRect.Max.Y - contentTop) / rowH) + 1);

        // Hover is resolved here, against the host-space rectangle, rather than inside the painter:
        // the painter may run into a region canvas, and the key below has to name the hovered row.
        var ptr = paper.PointerPos;
        _drawHoverRow = (ptr.X >= contentRect.Min.X && ptr.X <= contentRect.Max.X && ptr.Y >= contentTop && ptr.Y <= contentRect.Max.Y)
            ? (int)(((float)ptr.Y - contentTop) / rowH) : -1;
        // Only a row that is actually painted can show the hover tint; a pointer over the empty
        // area below the last row must not re-key the draw as it moves.
        if (_drawHoverRow < _drawFirst || _drawHoverRow > _drawLast) _drawHoverRow = -1;

        if (!Program.ConsolePaintIncremental)
        {
            paper.Draw(ref handle, _drawRowsAction);
            return;
        }

        var font = _drawFont!;
        uint styleHash = unchecked((uint)HashCode.Combine(
            HashCode.Combine(EditorTheme.Selected.ToArgb(), EditorTheme.Accent.ToArgb(), EditorTheme.BorderSoft.ToArgb(), EditorTheme.Neutral400.ToArgb(),
                Chrome.RowSelected.ToArgb(), Chrome.RowEven.ToArgb(), Chrome.RowOdd.ToArgb()),
            HashCode.Combine(EditorTheme.Ink300.ToArgb(), EditorTheme.Ink400.ToArgb(), EditorTheme.InkDim.ToArgb(), EditorTheme.InkFaint.ToArgb(),
                Chrome.RowText.ToArgb(), Chrome.RowSelectedText.ToArgb(), Chrome.BadgeBackground.ToArgb()),
            HashCode.Combine(EditorTheme.Blue400.ToArgb(), EditorTheme.Amber400.ToArgb(), EditorTheme.Red400.ToArgb()),
            // The mono font is the draw's resource dependency; the other row fonts and the row
            // text size are folded in by identity / value.
            HashCode.Combine(RuntimeHelpers.GetHashCode(EditorTheme.FontSemiBold ?? font), RuntimeHelpers.GetHashCode(EditorTheme.FontBold ?? font),
                EditorTheme.FontSizeSmall),
            _showTime, _logLineCount, _collapse, rowH));
        ulong detail = (ulong)(ushort)_drawFirst | (ulong)(ushort)(_drawLast + 1) << 16
            | (ulong)(ushort)(_selectedFilteredIndex + 1) << 32 | (ulong)(ushort)(_drawHoverRow + 1) << 48;
        styleHash = unchecked((uint)HashCode.Combine(styleHash, _selectionRevision));
        ulong version = (ulong)styleHash << 32 | _listVersion;
        paper.DrawVersioned(ref handle, "console.rows", version, detail, s_rowPaintSource, font, _drawRowsAction);
    }

    private void DrawRowsDeferred(Canvas canvas, Rect r)
        => DrawRows(canvas, r, _drawFont!, _drawRowH, _drawFirst, _drawLast, _drawHoverRow);

    private void DrawRows(Canvas canvas, Rect r, FontFile font, float rowH, int first, int last, int hoverRow)
    {
        float left = (float)r.Min.X, right = (float)r.Max.X, top = (float)r.Min.Y, w = (float)r.Size.X;
        float lineH = LogLineHeight(font);
        bool small = _logLineCount == 1;
        float iconSize = small ? Chrome.SmallIconSize : Chrome.LargeIconSize;
        float iconX = left + (small ? Chrome.SmallIconOffset : Chrome.LargeIconOffset);
        float textX = left + (small ? Chrome.SmallTextOffset : Chrome.LargeTextOffset);
        var normalText = Chrome.RowText;

        for (int vi = first; vi <= last; vi++)
        {
            // A mid-frame Clear/eviction must not retarget a deferred painter.
            if (vi < 0 || vi >= _filteredIndices.Count) break;
            if (!TryGetFilteredEntry(vi, out var msg)) continue;
            bool selected = (uint)vi < (uint)_filteredRowKeys.Count && _selectedRows.Contains(_filteredRowKeys[vi]);
            float rowY = top + vi * rowH;
            if (selected) canvas.RectFilled(left, rowY, w, rowH, Chrome.RowSelected);
            else canvas.RectFilled(left, rowY, w, rowH, (vi & 1) != 0 ? Chrome.RowOdd : Chrome.RowEven);

            // The installed Unity 7 32px row images are the exact bundled masters. The
            // separately bundled XEngine 16px variants differ from Unity's installed small
            // images, so draw the matching master into the 16px single-line slot as well.
            var (icon, tint) = EditorConsoleIcons.GetRow(msg.Severity, small: false);
            icon.Draw(canvas, new Rect(iconX, rowY + Chrome.RowTopPadding, iconX + iconSize,
                rowY + Chrome.RowTopPadding + iconSize), tint);
            float rightCursor = right - Chrome.RowRightMargin;
            if (_collapse)
            {
                int count = vi < _collapsedCounts.Count ? _collapsedCounts[vi] : msg.Count;
                TextLayout? badge = vi < _collapsedCountLayouts.Count ? _collapsedCountLayouts[vi] : null;
                if (badge == null)
                {
                    badge = canvas.CreateLayout(count.ToString(CultureInfo.InvariantCulture),
                        new TextLayoutSettings { Font = font, PixelSize = RowFontSize, LineHeight = 1f });
                    if (vi < _collapsedCountLayouts.Count) _collapsedCountLayouts[vi] = badge;
                }
                float bw = canvas.PixelToLogical((float)badge.Size.X) + Chrome.BadgeTextPadding * 2f;
                float bx = rightCursor - bw, by = rowY + (rowH - Chrome.BadgeHeight) * .5f;
                canvas.RoundedRectFilled(bx, by, bw, Chrome.BadgeHeight, Chrome.BadgeRadius, Chrome.BadgeBackground);
                canvas.DrawLayout(badge, bx + Chrome.BadgeTextPadding,
                    rowY + (rowH - canvas.PixelToLogical((float)badge.Size.Y)) * .5f,
                    selected ? Chrome.RowSelectedText : normalText);
                rightCursor = bx - Chrome.BadgeGap;
            }

            if (!_rowLayouts.TryGetValue(msg.Id, out var cached)
                || (_showTime && cached.Time != msg.TimeString) || !ReferenceEquals(cached.Trace, msg.StackTrace))
            {
                string[] text = RowTextLines(msg, _logLineCount, _showTime);
                var layouts = new TextLayout[text.Length];
                for (int i = 0; i < layouts.Length; i++)
                    layouts[i] = canvas.CreateLayout(text[i], new TextLayoutSettings
                        { Font = font, PixelSize = RowFontSize, LineHeight = 1f });
                cached = new RowLayoutCache(layouts, msg.TimeString, msg.StackTrace);
                // A concurrent eviction between snapshot and paint may leave a stale cached ID.
                if (_rowLayouts.Count >= MaxMessages && !_rowLayouts.ContainsKey(msg.Id)) _rowLayouts.Clear();
                _rowLayouts[msg.Id] = cached;
            }
            var lines = cached.Layouts;
            canvas.SaveState();
            canvas.IntersectScissor(textX, rowY, MathF.Max(0f, rightCursor - textX), rowH);
            for (int i = 0; i < lines.Length; i++)
                canvas.DrawLayout(lines[i], textX, rowY + Chrome.RowTopPadding + i * lineH,
                    selected ? Chrome.RowSelectedText : normalText);
            canvas.RestoreState();
        }
    }

    internal static string[] RowTextLines(LogEntry entry, int count, bool showTime)
    {
        // Native LogEntries supplies Unity's composed text. XEngine uses its own full message
        // followed by stack frames; timestamp is an inline prefix rather than a separate column.
        string text = DetailText(entry);
        var lines = new List<string>(Math.Clamp(count, 1, 10));
        int start = 0;
        while (lines.Count < Math.Clamp(count, 1, 10) && start < text.Length)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            int length = end - start;
            if (length > 0 && text[start + length - 1] == '\r') length--;
            lines.Add(text.Substring(start, length));
            start = end + 1;
        }
        if (lines.Count == 0) lines.Add(string.Empty);
        if (showTime) lines[0] = "[" + entry.TimeString + "] " + lines[0];
        return lines.ToArray();
    }

    // ================================================================
    //  Detail pane
    // ================================================================

    private DetailDocument? _detailDocument;
    private long _detailDocumentId;
    private uint _detailDocumentSelectionRevision;
    private DebugStackTrace? _detailDocumentTrace;
    private StackTraceLevel _detailDocumentLevel;
    private string? _detailDocumentAssets;
    private TextInputLinks? _detailShownLinks;
    internal sealed record DetailDocument(string Text, TextInputLinks Links);

    internal static DetailDocument BuildDetailDocument(LogEntry entry, StackTraceLevel level, Action<DebugStackFrame> open)
    {
        var text = new System.Text.StringBuilder(entry.FullMessage);
        var spans = new List<TextInputLinkSpan>();
        var frames = entry.StackTrace?.StackFrames ?? Array.Empty<DebugStackFrame>();
        if (level != StackTraceLevel.None)
            for (int i = 0; i < frames.Length; i++)
            {
                var frame = frames[i];
                if (level == StackTraceLevel.ScriptOnly && !IsScriptFrame(frame)) continue;
                text.Append('\n').Append(frame.Method ?? "?");
                if (string.IsNullOrEmpty(frame.FileName)) continue;
                text.Append(" (at ");
                int start = text.Length;
                text.Append(frame.FileName);
                if (frame.Line is int line) text.Append(':').Append(line.ToString(CultureInfo.InvariantCulture));
                if (!frame.FileName.StartsWith('<')) spans.Add(new TextInputLinkSpan(start, text.Length - start, i));
                text.Append(')');
            }
        string value = text.ToString();
        var links = new TextInputLinks(value, spans.ToArray(), EditorTheme.ConsoleChrome.DetailLink, id => open(frames[id]));
        return new DetailDocument(value, links);
    }

    private void DrawDetail(Paper paper, FontFile font, float width, float height)
    {
        var selected = SelectedEntry();
        using (paper.Column("con_detail").Width(width).Height(height).BackgroundColor(Chrome.DetailBackground).Enter())
        {
            AttachPaintRegion(paper, ref _detailPaintRegion);
            if (selected is not { } entry)
            {
                _detailDocument = null; _detailShownLinks = null;
                paper.Box("con_detail_empty").Width(UnitValue.Stretch()).Height(UnitValue.Stretch()).IsNotInteractable();
                return;
            }
            string? assets = Projects.Project.Current?.AssetsPath;
            if (_detailDocument == null || _detailDocumentId != entry.Id
                || _detailDocumentSelectionRevision != _activeDetailRevision
                || !ReferenceEquals(_detailDocumentTrace, entry.StackTrace) || _detailDocumentLevel != _stackTraceLevel
                || _detailDocumentAssets != assets)
            {
                _detailDocument = BuildDetailDocument(entry, _stackTraceLevel, OpenStackFrame);
                _detailDocumentId = entry.Id; _detailDocumentTrace = entry.StackTrace;
                _detailDocumentSelectionRevision = _activeDetailRevision;
                _detailDocumentLevel = _stackTraceLevel; _detailDocumentAssets = assets;
            }
            var document = _detailDocument;
            Origami.ScrollView(paper, "con_detail_body", width, height).Body(() =>
                DrawDetailText(paper, font, document, width - Chrome.DetailHorizontalInset));
        }
    }

    /// <summary>
    /// The message and stack trace as one read-only text area, so any part of it can be dragged over
    /// and copied the way it can in Unity's console — a plain text element offers no selection.
    /// </summary>
    private void DrawDetailText(Paper paper, FontFile font, DetailDocument document, float width)
    {
        var settings = ElementBuilder.TextInputSettings.Default;
        string text = document.Text;
        settings.Font = font;
        settings.TextColor = Chrome.DetailText;
        settings.Links = document.Links;
        settings.HideCaret = true;
        settings.ReadOnly = true;
        settings.DoWrap = true;

        // Picking another log entry while the pane still holds focus has to replace the text: the
        // field only adopts an external value on its own when unfocused.
        if (!string.Equals(text, _detailShownText, StringComparison.Ordinal) || !ReferenceEquals(document.Links, _detailShownLinks))
        {
            settings.ForceValue = text;
            _detailShownText = text;
            _detailShownLinks = document.Links;
        }

        // TabIndex + HookToParent mirrors Origami's text field: the wrapper takes focus and clicks
        // (so Ctrl+C and Ctrl+A reach the field), while the hooked text element keeps its own
        // cursor-placement and drag-select handlers.
        using (paper.Box("con_detail_sel").Width(width).Height(UnitValue.Auto)
            .Padding(Chrome.DetailPadding, Chrome.DetailPadding, Chrome.DetailPadding, Chrome.DetailPadding).TabIndex(0).Enter())
        {
            // Double-click selects a word; source paths are links and the menu also offers a jump.
            ContextMenu.RightClickMenu(paper, "con_detail_ctx", menu =>
            {
                menu.Item(Loc.Get("console.copy_details"), () => paper.SetClipboard(document.Text));
                DebugStackFrame? frame = FirstFrameWithFile();
                if (frame is { } target)
                    menu.Item(Loc.Get("console.open_source"), () => OpenStackFrame(target));
            });

            paper.Box("con_detail_txt").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                .HookToParent().IsNotInteractable()
                .FontSize(Chrome.DetailFontSize)
                .TextArea(text, settings);
        }
    }

    /// <summary>Topmost stack frame of the selected log that carries a source file, if any.</summary>
    private DebugStackFrame? FirstFrameWithFile()
    {
        return SelectedEntry() is { } entry ? FirstFrameWithFile(entry) : null;
    }

    /// <summary>Topmost stack frame in a log entry that carries a source file, if any.</summary>
    internal static DebugStackFrame? FirstFrameWithFile(LogEntry entry)
    {
        var frames = entry.StackTrace?.StackFrames;
        if (frames == null) return null;
        for (int i = 0; i < frames.Length; i++)
        {
            if (!string.IsNullOrEmpty(frames[i].FileName)) return frames[i];
        }
        return null;
    }

    private LogEntry? SelectedEntry()
    {
        if (_activeDetailRow is not { } key) return null;
        // Selection may remain latent through a search filter, but the detail pane follows only a
        // currently visible active row. Clearing the search restores it from the stable row key.
        if (!_filteredRowKeys.Contains(key)) return null;
        lock (_messagesLock)
        {
            if (key.Group is { } group)
            {
                for (int i = _messages.Count - 1; i >= 0; i--)
                {
                    var candidate = _messages[i];
                    if (candidate.GroupGeneration == key.GroupGeneration
                        && candidate.FullMessage == group.Message && candidate.Severity == group.Severity)
                        return candidate;
                }
                return null;
            }

            int index = FindEntryIndex(key.EntryId);
            if (index < 0 || key.Occurrence >= _messages[index].Count) return null;
            return _messages[index];
        }
    }

    private void ResetSelection()
    {
        bool changed = _selectedRows.Count != 0;
        _selectedRows.Clear();
        _selectionAnchor = null;
        SetActiveDetailRow(null);
        _selectedFilteredIndex = -1;
        if (changed) _selectionRevision++;
    }

    private void SetActiveDetailRow(ConsoleRowKey? key)
    {
        if (_activeDetailRow == key) return;
        _activeDetailRow = key;
        _activeDetailRevision++;
    }

    private void SelectFilteredRow(int row)
    {
        SelectFilteredRow(row, control: false, shift: false);
    }

    private void SelectFilteredRow(int row, bool control, bool shift)
    {
        if ((uint)row >= (uint)_filteredRowKeys.Count) return;
        SelectCapturedRowKey(_filteredRowKeys[row], control, shift);
    }

    // Resolve a captured identity against the latest view before applying a delayed row action.
    // It prevents a stale callback from selecting whatever new message happens to occupy its old index.
    private void SelectCapturedRowKey(ConsoleRowKey key, bool control, bool shift)
    {
        if (!IsLiveRowKey(key)) return;
        int row = _filteredRowKeys.IndexOf(key);
        if (row < 0 || !TryGetFilteredEntry(row, out _)) return;
        bool changed = false;
        if (shift)
        {
            int anchor = _selectionAnchor is { } anchorKey ? _filteredRowKeys.IndexOf(anchorKey) : -1;
            if (anchor < 0) { anchor = row; _selectionAnchor = key; }
            if (!control)
            {
                changed = _selectedRows.Count != 0;
                _selectedRows.Clear();
            }
            int start = Math.Min(anchor, row), end = Math.Max(anchor, row);
            for (int i = start; i <= end; i++) changed |= _selectedRows.Add(_filteredRowKeys[i]);
        }
        else if (control)
        {
            if (!_selectedRows.Add(key)) { _selectedRows.Remove(key); changed = true; }
            else changed = true;
            _selectionAnchor = key;
        }
        else
        {
            changed = _selectedRows.Count != 1 || !_selectedRows.Contains(key);
            _selectedRows.Clear();
            _selectedRows.Add(key);
            _selectionAnchor = key;
        }

        SetActiveDetailRow(key);
        _selectedFilteredIndex = row;
        if (changed) _selectionRevision++;
    }

    private void SelectRightClickedRow(int row)
    {
        if ((uint)row >= (uint)_filteredRowKeys.Count) return;
        SelectRightClickedRowKey(_filteredRowKeys[row]);
    }

    private void SelectRightClickedRowKey(ConsoleRowKey key)
    {
        if (!IsLiveRowKey(key)) return;
        int row = _filteredRowKeys.IndexOf(key);
        if (row < 0 || !TryGetFilteredEntry(row, out _)) return;
        if (!_selectedRows.Contains(key))
        {
            _selectedRows.Clear();
            _selectedRows.Add(key);
            _selectionAnchor = key;
            _selectionRevision++;
        }
        SetActiveDetailRow(key);
        _selectedFilteredIndex = row;
    }

    private void SelectAllFilteredRows()
    {
        bool changed = false;
        for (int row = 0; row < _filteredRowKeys.Count; row++)
            changed |= _selectedRows.Add(_filteredRowKeys[row]);
        if (_selectionAnchor == null && _filteredRowKeys.Count > 0)
            _selectionAnchor = _activeDetailRow is { } active && _filteredRowKeys.Contains(active)
                ? active : _filteredRowKeys[0];
        if (changed) _selectionRevision++;
    }

    private void CopySelectedVisibleMessages(Paper paper)
    {
        string text = BuildSelectedVisibleMessages();
        if (text.Length > 0) paper.SetClipboard(text);
    }

    private string BuildSelectedVisibleMessages()
    {
        var text = new System.Text.StringBuilder();
        for (int row = 0; row < _filteredRowKeys.Count; row++)
        {
            if (!_selectedRows.Contains(_filteredRowKeys[row]) || !TryGetFilteredEntry(row, out var entry)) continue;
            text.AppendLine(entry.FullMessage);
        }
        return text.ToString();
    }

    // Call under the store lock. A full-store append shifts every live index.
    private static int FindEntryIndex(long id, int hint = -1)
    {
        if (id == 0) return -1;
        if ((uint)hint < (uint)_messages.Count && _messages[hint].Id == id) return hint;
        for (int i = 0; i < _messages.Count; i++) if (_messages[i].Id == id) return i;
        return -1;
    }

    private bool TryGetFilteredEntry(int row, out LogEntry entry)
    {
        entry = default;
        if ((uint)row >= (uint)_filteredIndices.Count) return false;
        int hint = _filteredIndices[row];
        lock (_messagesLock)
        {
            int index = FindEntryIndex(_filteredStoreIds[hint], hint);
            if (index < 0) return false;
            entry = _messages[index]; return true;
        }
    }

    private static void SaveLayoutCaches(LogEntry painted, int hint)
    {
        lock (_messagesLock)
        {
            int index = FindEntryIndex(painted.Id, hint);
            if (index < 0) return;
            var current = _messages[index];
            current.NameLayout ??= painted.NameLayout;
            current.MessageLayout ??= painted.MessageLayout;
            if (current.TimeString == painted.TimeString) current.TimeLayout ??= painted.TimeLayout;
            if (current.Count == painted.Count) current.CountLayout ??= painted.CountLayout;
            if (ReferenceEquals(current.StackTrace, painted.StackTrace))
            {
                current.SourceLayout ??= painted.SourceLayout;
                current.StackLayout ??= painted.StackLayout;
            }
            _messages[index] = current;
        }
    }

    /// <summary>Message plus stack trace, in the shape people expect to paste into a bug report.</summary>
    private static string DetailText(LogEntry entry)
        => entry.StackTrace == null
            ? entry.FullMessage
            : entry.FullMessage + "\n" + entry.StackTrace;

    // A thread that owns the log store may already be suspended during a fatal exception.
    internal static string DumpRecentLogsForCrash()
    {
        if (!System.Threading.Monitor.TryEnter(_messagesLock))
            return "(console busy, recent logs unavailable)";
        try { return DumpRecentLogs(); }
        finally { System.Threading.Monitor.Exit(_messagesLock); }
    }

    /// <summary>
    /// The shared log store as plain text ("HH:mm:ss [severity] message + stack"), oldest first —
    /// what the Bug Reporter attaches and what CrashHandler writes into its crash records.
    /// Collapsed repeats are expanded to their full count so no occurrence is lost.
    /// </summary>
    public static string DumpRecentLogs(int maxEntries = MaxMessages)
    {
        lock (_messagesLock)
        {
            int count = _messages.Count;
            int start = Math.Max(0, count - maxEntries);
            var sb = new System.Text.StringBuilder();
            for (int i = start; i < count; i++)
            {
                var m = _messages[i];
                sb.Append(m.TimeString).Append(" [").Append(m.Severity.ToString().ToLowerInvariant()).Append(']');
                if (m.Count > 1) sb.Append(" x").Append(m.Count);
                sb.Append(' ').AppendLine(DetailText(m));
            }
            return sb.ToString();
        }
    }

    private static void OpenStackFrame(DebugStackFrame frame)
        => RouteStackFrame(frame, EditorUtils.OpenUrl, ExternalCodeEditor.Open, System.IO.File.Exists);

    /// <summary>Routes Unity-style Console links without invoking external processes in tests.</summary>
    internal static bool RouteStackFrame(DebugStackFrame frame, Action<string> openUrl,
        Action<string, int, int> openFile, Func<string, bool> fileExists)
    {
        string target = frame.FileName;
        if (string.IsNullOrEmpty(target)) return false;

        // Uri treats drive-qualified Windows paths (for example C:/src/File.cs) as absolute
        // one-letter schemes on some platforms. Keep filesystem roots on the existing editor path.
        bool filesystemPath = target[0] is '/' or '\\'
            || (target.Length >= 2 && char.IsAsciiLetter(target[0]) && target[1] == ':');
        string normalizedUri = target.Replace('\\', '/');
        if (!filesystemPath && Uri.IsWellFormedUriString(normalizedUri, UriKind.Absolute))
        {
            // Match Unity: use slash-normalized text only to classify the target, then pass the
            // original href to the platform URL handler.
            openUrl(target);
            return true;
        }

        if (!fileExists(target)) return false;
        openFile(target, frame.Line ?? 0, frame.Column ?? 0);
        return true;
    }

    /// <summary>
    /// "Script Only" keeps frames that come from the current project's own sources; engine and BCL
    /// frames (no file, or a file outside the project) are hidden. Without an open project, any
    /// frame with a source file counts as script.
    /// </summary>
    private static bool IsScriptFrame(DebugStackFrame frame)
    {
        if (string.IsNullOrEmpty(frame.FileName)) return false;
        string? assets = Projects.Project.Current?.AssetsPath;
        if (string.IsNullOrEmpty(assets)) return true;
        return frame.FileName.StartsWith(assets, StringComparison.OrdinalIgnoreCase);
    }

    // Class the log originated from (first captured frame's declaring type), for the source label.
    private static string? SourceOf(LogEntry msg)
    {
        var frames = msg.StackTrace?.StackFrames;
        if (frames == null || frames.Length == 0) return null;
        string? method = frames[0].Method;
        if (string.IsNullOrEmpty(method)) return null;
        int dot = method.LastIndexOf('.');
        return dot > 0 ? method[..dot] : method;
    }

    private static (IOrigamiIcon, Color, string) LevelOf(LogSeverity s) => s switch
    {
        LogSeverity.Warning => (EditorIcons.TriangleExclamation_I, EditorTheme.Amber400, "warning"),
        LogSeverity.Error or LogSeverity.Exception => (EditorIcons.CircleExclamation_I, EditorTheme.Red400, "error"),
        _ => (EditorIcons.CircleInfo_I, EditorTheme.Blue400, "info"),
    };

    private void RebuildFilteredList()
    {
        _listVersion++;
        var selectionView = (_showInfo, _showWarnings, _showErrors, _collapse);
        if (selectionView != _selectionView) ResetSelection();
        _selectionView = selectionView;
        _selectedFilteredIndex = -1;
        _filteredIndices.Clear();
        _filteredRowKeys.Clear();
        _collapsedCounts.Clear();
        _collapsedCountLayouts.Clear();
        lock (_messagesLock)
        {
            // Retain unchanged entry layouts during a busy stream, while bounding retained identities
            // by the store cap. No per-rebuild sets/arrays or all-entry text shaping.
            _liveRowIds.Clear();
            _liveOccurrenceCounts.Clear();
            for (int i = 0; i < _messages.Count; i++)
            {
                var msg = _messages[i];
                _liveRowIds.Add(msg.Id);
                _liveOccurrenceCounts[msg.Id] = msg.Count;
                _filteredStoreIds[i] = msg.Id;
            }
            _expiredRowIds.Clear();
            foreach (var id in _rowLayouts.Keys)
                if (!_liveRowIds.Contains(id)) _expiredRowIds.Add(id);
            for (int i = 0; i < _expiredRowIds.Count; i++) _rowLayouts.Remove(_expiredRowIds[i]);

            _expiredSelections.Clear();
            foreach (var key in _selectedRows)
                if (!IsLiveRowKey(key)) _expiredSelections.Add(key);
            for (int i = 0; i < _expiredSelections.Count; i++) _selectedRows.Remove(_expiredSelections[i]);
            bool selectionExpired = _expiredSelections.Count != 0;
            if (_selectionAnchor is { } anchor && !IsLiveRowKey(anchor)) { _selectionAnchor = null; selectionExpired = true; }
            if (_activeDetailRow is { } active && !IsLiveRowKey(active)) { SetActiveDetailRow(null); selectionExpired = true; }
            if (selectionExpired) _selectionRevision++;

            if (_collapse)
            {
                // Unity's Collapse groups identical logs globally (not just adjacent repeats):
                // one row per (message, severity), newest occurrence on top, total count badge.
                _collapseRowByKey.Clear();
                for (int i = _messages.Count - 1; i >= 0; i--)
                {
                    var msg = _messages[i];
                    if (!ShouldShow(msg.Severity)) continue;
                    if (!EditorUtils.MatchesSearch(msg.FullMessage, _searchText)) continue;

                    var group = new CollapsedGroupKey(msg.FullMessage, msg.Severity);
                    var key = (msg.FullMessage, msg.Severity);
                    if (_collapseRowByKey.TryGetValue(key, out int row)
                        && (uint)row < (uint)_collapsedCounts.Count)
                    {
                        _collapsedCounts[row] += msg.Count;
                        _collapsedCountLayouts[row] = null;
                    }
                    else
                    {
                        _collapseRowByKey[key] = _filteredIndices.Count;
                        _filteredIndices.Add(i);
                        _filteredRowKeys.Add(new ConsoleRowKey(0, 0, group, msg.GroupGeneration));
                        _collapsedCounts.Add(msg.Count);
                        _collapsedCountLayouts.Add(null);
                    }
                }
            }
            else
            {
                for (int i = _messages.Count - 1; i >= 0; i--)
                {
                    var msg = _messages[i];
                    if (!ShouldShow(msg.Severity)) continue;
                    if (!EditorUtils.MatchesSearch(msg.FullMessage, _searchText)) continue;

                    // Count is an aggregate, so each visible occurrence receives its insertion
                    // ordinal. Reverse emission matches newest-first UI order without shifting keys.
                    for (int t = msg.Count - 1; t >= 0; t--)
                    {
                        _filteredIndices.Add(i);
                        _filteredRowKeys.Add(new ConsoleRowKey(msg.Id, t, null, 0));
                    }
                }
            }

            if (_activeDetailRow is { } selected)
            {
                for (int row = 0; row < _filteredRowKeys.Count; row++)
                    if (_filteredRowKeys[row] == selected) { _selectedFilteredIndex = row; break; }
            }
        }
    }

    // Called while holding _messagesLock during a rebuild, or against the same lock from detail
    // resolution. A Collapse group key is valid only for its current live-log generation.
    private bool IsLiveRowKey(ConsoleRowKey key)
    {
        if (key.Group is { } group)
            return s_liveCollapsedGroups.TryGetValue(group, out var state) && state.Generation == key.GroupGeneration;
        return _liveOccurrenceCounts.TryGetValue(key.EntryId, out int count)
            && key.Occurrence >= 0 && key.Occurrence < count;
    }

    private bool ShouldShow(LogSeverity severity) => severity switch
    {
        LogSeverity.Normal or LogSeverity.Success => _showInfo,
        LogSeverity.Warning => _showWarnings,
        LogSeverity.Error or LogSeverity.Exception => _showErrors,
        _ => true,
    };

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        state["detailHeight"] = _detailHeight;
        state["showTime"] = _showTime;
        state["useMonospaceFont"] = _useMonospaceFont;
        state["collapse"] = _collapse;
        state["logLineCount"] = _logLineCount;
        state["errorPause"] = _errorPause;
        state["clearOnPlay"] = _clearOnPlay;
        state["clearOnBuild"] = _clearOnBuild;
        state["clearOnRecompile"] = _clearOnRecompile;
        state["stackTrace"] = (int)_stackTraceLevel;
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        float detailHeight = state["detailHeight"]?.GetValue<float>() ?? _detailHeight;
        _detailHeight = detailHeight < 0f ? -1f : Math.Clamp(detailHeight, MinDetailHeight, 600f);
        _showTime = state["showTime"]?.GetValue<bool>() ?? _showTime;
        _useMonospaceFont = state["useMonospaceFont"]?.GetValue<bool>() ?? _useMonospaceFont;
        _collapse = state["collapse"]?.GetValue<bool>() ?? _collapse;
        // Older layouts stored a bool. Preserve their chosen one/two-line density.
        SetLogLineCount(state["logLineCount"]?.GetValue<int>()
            ?? (state["multiLine"] is { } legacy ? (legacy.GetValue<bool>() ? 2 : 1) : _logLineCount));
        _errorPause = state["errorPause"]?.GetValue<bool>() ?? _errorPause;
        _clearOnPlay = state["clearOnPlay"]?.GetValue<bool>() ?? _clearOnPlay;
        _clearOnBuild = state["clearOnBuild"]?.GetValue<bool>() ?? _clearOnBuild;
        _clearOnRecompile = state["clearOnRecompile"]?.GetValue<bool>() ?? _clearOnRecompile;
        int stackLevel = state["stackTrace"]?.GetValue<int>() ?? (int)_stackTraceLevel;
        if (stackLevel is >= 0 and <= (int)StackTraceLevel.Full)
            _stackTraceLevel = (StackTraceLevel)stackLevel;
    }
}
