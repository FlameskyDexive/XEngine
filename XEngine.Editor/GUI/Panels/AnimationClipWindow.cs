// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

using XEngine.Echo;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Scribe;
using XEngine.Vector;

using TextAlignment = XEngine.PaperUI.TextAlignment;
using AnimationCurve = XEngine.Runtime.AnimationCurve;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// The Animation Clip editor — a dockable dopesheet over an <see cref="AnimationClip"/>: a left-side
/// bone list with Position/Rotation/Scale channels, a time ruler, a draggable playhead with Play/Pause,
/// and click-to-select / add / drag / delete keyframe diamonds on all channels.
/// </summary>
public partial class AnimationClipWindow : DockPanel, IScriptReloadCleanup
{
    public override string Title => "Animation";
    public override string Icon => EditorIconBindings.PanelAnimation;

    private readonly AnimationClipEditorModel _model = new();
    private readonly AnimationCurve?[] _curveBuf = new AnimationCurve?[4];
    private readonly List<AnimationClipEditorModel.PropertyRow> _rows = new();
    private readonly List<float> _rowTimes = new();
    private bool _subscribed;

    private static readonly float ToolbarHeight = AnimationEditorChrome.ToolbarHeight;
    private const float RulerHeight = 21f; // Timeline header ruler height.
    private const float EventHeaderHeight = 21f;
    private static readonly float ChannelRowHeight = AnimationEditorChrome.RowHeight;
    private const float DiamondRadiusPx = 6f;
    private const float SplitterSize = 4f;
    private const float InitialLeft = 250f;
    private const float MinLeft = 200f;
    private const float MinRight = 200f;

    private double _playbackTime;
    private bool _isPlaying;
    private DateTime _lastFrameTime = DateTime.UtcNow;
    private bool _scrubbing;
    private bool _showCurves;
    private bool _showAddProperty;
    private bool _timelineHovered;
    private float _lastTimelineWidth = 1f;
    private bool _draggingKey;
    private float _dragKeyFromTime;
    private bool _dragUndoArmed;
    private bool _marquee;
    private bool _marqueeAdditive;
    private float _marqueeX0, _marqueeY0, _marqueeX1, _marqueeY1;
    private bool _skipNextClick;
    private float _leftWidth = InitialLeft;
    private float _curveSplit = 0.35f; // Legacy layout data; content modes now occupy the same rect.
    private bool _layoutLoaded;

    private FontFile? _font;

    private static readonly Color32 PosColor = AnimationEditorChrome.ChannelPosition;
    private static readonly Color32 RotColor = AnimationEditorChrome.ChannelRotation;
    private static readonly Color32 SclColor = AnimationEditorChrome.ChannelScale;
    private static readonly Color32 SelectedColor = AnimationEditorChrome.Keyframe32;
    private static readonly Color32 PlayheadColor = AnimationEditorChrome.Playhead32;
    private static readonly Color32 CompX = new(231, 76, 60, 255);
    private static readonly Color32 CompY = new(46, 204, 113, 255);
    private static readonly Color32 CompZ = new(52, 152, 219, 255);
    private static readonly Color32 CompW = new(241, 196, 15, 255);

    public AnimationClip? CurrentClip => _model.Clip;
    public GameObject? CurrentRoot => _model.Root;
    public float PlaybackTime => (float)_playbackTime;
    public AnimationClipEditorModel Model => _model;
    public float SidebarWidth
    {
        get => _leftWidth;
        set => _leftWidth = ClampLeftWidth(value);
    }
    public float CurveSplit
    {
        get => _curveSplit;
        set => _curveSplit = Math.Clamp(value, 0.15f, 0.85f);
    }

    public override bool SerializeState(JsonObject state)
    {
        state["sidebarWidth"] = _leftWidth;
        state["curveSplit"] = _curveSplit;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state.TryGetPropertyValue("sidebarWidth", out JsonNode? sw) && sw is JsonValue sv && sv.TryGetValue(out float sidebar))
            _leftWidth = ClampLeftWidth(sidebar);
        if (state.TryGetPropertyValue("curveSplit", out JsonNode? cs) && cs is JsonValue cv && cv.TryGetValue(out float split))
            _curveSplit = Math.Clamp(split, 0.15f, 0.85f);
        _layoutLoaded = true;
    }

    public void OnScriptReloadCleanup()
    {
        _queryTypes.Clear();
        DisposePaintRegions();
        PublishContinuousPresent(false, ref _countedContinuous);
        SetClip(null);
    }

    public override void OnClosed()
    {
        CloseToolbarMenu();
        _toolbarBindingVersion++;
        _sampleRateContextVersion++;
        ClearCurveBindings();
        CloseAddPropertyPopup(release: true);
        CompleteEventDrag();
        DisposePaintRegions();
        PublishContinuousPresent(false, ref _countedContinuous);
        StopRecordingSession();
        _previewEnabled = false;
        AnimationPreviewSession.Instance.Stop();
        if (_subscribed) { Selection.OnSelectionChanged -= TryLoadFromSelection; _subscribed = false; }
    }

    [MenuItem("Window/Animation/Animation", priority: 21)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(AnimationClipWindow));

    public void Bind(GameObject? root, AnimationClip? clip)
    {
        _model.Root = root;
        SetClip(clip);
    }

    public void SetClip(AnimationClip? clip)
    {
        CloseToolbarMenu();
        _toolbarBindingVersion++;
        _sampleRateContextVersion++;
        ClearCurveBindings();
        CloseAddPropertyPopup(release: true);
        CompleteEventDrag();
        StopRecordingSession();
        AnimationPreviewSession.Instance.Stop();
        _previewEnabled = false;
        _model.SetClip(clip);
        _font = EditorTheme.Font ?? _font;
        _playbackTime = 0;
        _isPlaying = false;
        PublishContinuousPresent(false, ref _countedContinuous);
        _lastAddEventTime = null;
        _selectedEventIndex = -1;
        _showAddProperty = false;
        _draggingKey = false;
        _scrubbing = false;
        if (clip == null)
            AnimationPreviewSession.Instance.Stop();
    }

    private void TryLoadFromSelection()
    {
        if (Selection.ActiveObject is GameObject go)
        {
            BindFromSceneObject(go);
            return;
        }

        var selected = Selection.Selected;
        for (int i = 0; i < selected.Count; i++)
        {
            if (selected[i] is GameObject sceneGo)
            {
                BindFromSceneObject(sceneGo);
                return;
            }
        }

        if (Selection.ActiveObject is not ContentItem ci || ci.IsFolder) return;

        AnimationClip? clip = null;

        if (ci.IsSubAsset)
        {
            clip = AssetDatabase.Get(ci.Guid) as AnimationClip;
        }
        else if (ci.RelativePath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
        {
            Guid guid = ci.Guid;
            if (guid == Guid.Empty)
            {
                var entry = EditorAssetBackend.Instance?.GetEntry(ci.RelativePath);
                guid = entry?.Guid ?? Guid.Empty;
            }
            if (guid != Guid.Empty)
                clip = AssetDatabase.Get(guid) as AnimationClip;
        }

        if (clip != null && clip != _model.Clip)
        {
            _model.Root = AnimationWindowBinding.FindAnimationRoot(SelectedSceneObject());
            SetClip(clip);
        }
    }

    private void BindFromSceneObject(GameObject go)
    {
        GameObject root = AnimationWindowBinding.FindAnimationRoot(go) ?? go;
        bool rootChanged = !ReferenceEquals(_model.Root, root);
        _model.Root = root;
        var clips = new List<AnimationClip>();
        AnimationWindowBinding.CollectClips(root, clips);
        if (clips.Count == 0)
        {
            SetClip(null);
            return;
        }
        if (_model.Clip == null || !clips.Contains(_model.Clip))
            SetClip(clips[0]);
        else if (rootChanged)
            SetClip(_model.Clip);
        else
            _model.RefreshAvailableClips();
    }

    private static GameObject? SelectedSceneObject()
    {
        if (Selection.ActiveObject is GameObject go) return go;
        var selected = Selection.Selected;
        for (int i = 0; i < selected.Count; i++)
            if (selected[i] is GameObject g)
                return g;
        return null;
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        using var profilerScope = EditorProfiler.BeginCpuScope("Animation");
        _model.TimeViewMargin = 40;
        if (!_subscribed)
        {
            Selection.OnSelectionChanged += TryLoadFromSelection;
            _subscribed = true;
            TryLoadFromSelection();
        }

        // A removed/unloaded asset must leave a disabled toolbar before layout or shortcuts
        // access its curves. SetClip also retires the old preview and interaction sessions.
        if (_model.Clip is { IsDisposed: true }) SetClip(null);
        ReconcileReadOnlyVisibility();
        ReconcileQueryMode();
        if (EnableQueryBuilder) EnsureQueryCatalog();

        var now = DateTime.UtcNow;
        double dt = (now - _lastFrameTime).TotalSeconds;
        _lastFrameTime = now;
        if (_isPlaying && !_scrubbing && _model.Clip != null && _model.Clip.Duration > 0)
        {
            _playbackTime += dt;
            if (_playbackTime >= _model.Clip.Duration)
                _playbackTime %= _model.Clip.Duration;
        }

        bool animationOwnsKeyboard = CanHandleAnimationKeyboard(paper);
        if (animationOwnsKeyboard && paper.IsKeyPressed(PaperKey.Delete) && !_model.ClipIsReadOnly && !Application.IsPlaying)
        {
            if (_model.HasKeyframeSelection)
            {
                if (_showCurves || QueryDopesheet) DeleteDisplayedCurveKeys();
                else { SnapshotClip(); _model.RemoveSelectedKeys(); }
            }
            else if (_selectedEventIndex >= 0)
                RemoveSelectedEvent();
        }

        // Unity dispatches Animation shortcuts to the focused window, independent of pointer position.
        if (animationOwnsKeyboard)
        {
            bool ctrl = Ctrl(paper);
            if (ctrl && paper.IsKeyPressed(PaperKey.C) && _model.SelectedKeys.Count > 0)
            { if (_showCurves || QueryDopesheet) CopyDisplayedCurveKeys(); else _model.CopySelectedKeys(); }
            else if (ctrl && paper.IsKeyPressed(PaperKey.V) && !_model.ClipIsReadOnly && !Application.IsPlaying)
            {
                if (_showCurves || QueryDopesheet) PasteDisplayedCurveKeys((float)_playbackTime);
                else if (_model.CopiedKeyCount > 0) { SnapshotClip(); _model.PasteKeys((float)_playbackTime); }
            }
            else if (!ctrl && paper.IsKeyPressed(PaperKey.K) && !_model.ClipIsReadOnly)
                AddKeyframeAtPlayhead();
            else if (!ctrl && paper.IsKeyPressed(PaperKey.F) && _model.HasKeyframeSelection)
                _model.FrameSelection();
            else if (!ctrl && paper.IsKeyPressed(PaperKey.A))
                _model.FrameAll();
        }

        if (_timelineHovered && paper.IsPointerDown(PaperMouseBtn.Middle) && paper.IsPointerMoving)
        {
            float span = _model.ViewEndTime - _model.ViewStartTime;
            _model.PanView(-(float)paper.PointerDelta.X / _model.TimePixelSpan(_lastTimelineWidth) * span);
            if (_showCurves && _drawCurveHeight > 0 && _scrollSession == null)
            {
                CurveValueRange(out float min, out float max);
                double delta = paper.PointerDelta.Y / CurvePlotHeight(_drawCurveHeight) * ((double)max - min);
                SetScrollRange(true, -max - delta, -min - delta);
            }
        }

        TickRecordingOrPreview();
        EnsureLayoutLoaded();
        FillFilteredRows();
        PublishContinuousPresent(_isPlaying || _recording || _scrubbing || _draggingKey || _marquee || _draggingEvent,
            ref _countedContinuous);

        using (paper.Column("animclip_root").Size(width, height).Enter())
        {
            DrawToolbar(paper, width);
            float toolbarHeight = GetToolbarHeight(width);
            if (_model.Clip != null)
            {
                float bannerH = _model.ClipIsReadOnly ? 22f : 0f;
                float bodyH = Math.Max(1f, height - toolbarHeight - bannerH);
                if (_model.ClipIsReadOnly)
                    DrawReadOnlyBanner(paper, width);
                float left = FitLeftWidth(_leftWidth, width);
                using (paper.Row("animclip_body").Width(width).Height(bodyH).Enter())
                {
                    DrawLeftPane(paper, left, bodyH);
                    DrawVSplitter(paper, bodyH, width, left);
                    DrawRightPane(paper, width - left - SplitterSize, bodyH);
                }
            }
            else if (_model.NeedsCreatePrompt)
                DrawCreatePrompt(paper, width, Math.Max(1f, height - toolbarHeight));
            else
            {
                string empty = _model.Root != null
                    ? $"No clips on {_model.Root.Name}. Create an Animation Clip to begin."
                    : AnimationEditorChrome.EmptyClip;
                paper.Box("animclip_empty").Width(width).Height(Math.Max(1f, height - toolbarHeight))
                    .BackgroundColor(AnimationEditorChrome.Canvas)
                    .Text(empty, EditorTheme.DefaultFont!)
                    .TextColor(AnimationEditorChrome.TextMuted)
                    .Alignment(TextAlignment.MiddleCenter);
            }
        }
    }

    private void DrawToolbar(Paper paper, float width)
    {
        int rows = (int)(GetToolbarHeight(width) / ToolbarHeight);
        using var toolbar = paper.Column("animclip_toolbar").Width(width).Height(rows * ToolbarHeight)
            .BackgroundColor(AnimationEditorChrome.Panel).Enter();
        paper.Box("animclip_toolbar_border").PositionType(PositionType.SelfDirected)
            .Position(0, rows * ToolbarHeight - 1).Size(width, 1)
            .BackgroundColor(System.Drawing.Color.FromArgb(35, 35, 35)).IsNotInteractable();
        using (paper.Row("animclip_tb").Width(width).Height(ToolbarHeight)
            .Padding(2, 2, 0, 0).ColBetween(0).Enter())
        {
            // Installed UXML: clipPanel, timeline-toolbar, animation-options in one 22px row.
            // Narrow windows wrap groups as an explicit usability adaptation.
            float pickerWidth = Math.Min(250f, Math.Max(1f, width - ContentSwitcherWidth - 33f));
            using (paper.Row("animclip_clip_panel").Width(pickerWidth + 3).Height(ToolbarHeight)
                .Padding(0, 3, 1, 1).Enter())
                DrawClipPicker(paper, pickerWidth);
            if (_model.Clip != null && rows == 1)
            {
                DrawToolbarTransport(paper);
                DrawTimeFields(paper);
            }
            paper.Box("animclip_tb_spring").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
            DrawContentSwitcher(paper);
            DrawToolbarOptions(paper);
        }
        if (rows > 1)
        {
            using (paper.Row("animclip_tb_play").Width(width).Height(ToolbarHeight)
                .Padding(2, 2, 0, 0).ColBetween(0).Enter())
            {
                DrawToolbarTransport(paper);
                if (rows == 2) DrawTimeFields(paper);
            }
        }
        if (rows == 3)
        {
            using (paper.Row("animclip_tb_fields").Width(width).Height(ToolbarHeight)
                .Padding(2, 2, 0, 0).Enter())
                DrawTimeFields(paper);
        }
    }

    private float GetToolbarHeight(float width) =>
        ToolbarHeight * (_model.Clip == null || width >= 900f ? 1 : width >= 640f ? 2 : 3);

    private void DrawToolbarTransport(Paper paper)
    {
        using (paper.Row("animclip_play_controls").Width(204).Height(ToolbarHeight)
            .Padding(0, 0, 1, 1).ColBetween(0).Enter())
            DrawPlaybackControls(paper);
    }

    private void DrawClipPicker(Paper paper, float width)
    {
        // Unity-style clip picker: the dropdown itself carries the current clip name, and lists
        // every available clip plus a trailing "Create New Clip…" entry (Animator-window feel).
        const string createNew = "+ Create New Clip…";
        if (_model.AvailableClips.Count > 0)
        {
            var names = new List<string>(_model.AvailableClips.Count + 1);
            int sel = -1;
            for (int i = 0; i < _model.AvailableClips.Count; i++)
            {
                var c = _model.AvailableClips[i];
                string n = string.IsNullOrEmpty(c.Name) ? "(unnamed)" : c.Name;
                names.Add(n);
                if (ReferenceEquals(c, _model.Clip)) sel = i;
            }
            names.Add(createNew);
            int createIndex = names.Count - 1;
            Origami.Dropdown(paper, "animclip_pick", sel, si =>
            {
                if (si == createIndex)
                {
                    PromptCreateClip();
                    return;
                }
                if ((uint)si < (uint)_model.AvailableClips.Count)
                    SetClip(_model.AvailableClips[si]);
            }, names).Width(width).Height(20).Show();
        }
        else
        {
            Origami.Button(paper, "animclip_new_empty", createNew, PromptCreateClip)
                .Ghost().Width(width).Height(20).Show();
        }

    }

    private void DrawCreatePrompt(Paper paper, float width, float height)
    {
        string name = _model.Root?.Name ?? "the selected object";
        using (paper.Column("animclip_create").Width(width).Height(height)
            .BackgroundColor(AnimationEditorChrome.Canvas)
            .Enter())
        {
            paper.Box("animclip_create_msg").Width(width).Height(Math.Max(40f, height - 36f))
                .Text(string.Format(AnimationEditorChrome.EmptyClipCreate, name), EditorTheme.DefaultFont!)
                .TextColor(AnimationEditorChrome.TextMuted)
                .Alignment(TextAlignment.MiddleCenter);
            Origami.Button(paper, "animclip_create_btn", "Create", PromptCreateClip)
                .Height(24).Show();
        }
    }

    private void DrawReadOnlyBanner(Paper paper, float width)
    {
        using (paper.Row("animclip_ro").Width(width).Height(22)
            .BackgroundColor(AnimationEditorChrome.Selection)
            .Padding(6, 2, 2, 0).ColBetween(8).Enter())
        {
            Origami.Label(paper, "animclip_ro_msg", "Imported clip is read-only.").Show();
            Origami.Button(paper, "animclip_dup", "Duplicate to edit", DuplicateToEdit)
                .Ghost().Height(18).Show();
        }
    }

    private void PromptCreateClip()
    {
        string? start = Project.Current?.AssetsPath;
        EditorApplication.OpenFileDialog(FileDialogMode.Save, path =>
        {
            if (string.IsNullOrEmpty(path)) return;
            FinishCreateClip(path);
        }, startPath: start, filters: new[] { "*.anim" }, filterLabels: new[] { "Animation Clip (*.anim)" });
    }

    private void FinishCreateClip(string path)
    {
        var db = EditorAssetBackend.Instance;
        var clip = AnimationWindowBinding.CreateEmptyClip(Path.GetFileNameWithoutExtension(path));
        if (db != null && Project.Current != null)
        {
            string assets = Project.Current.AssetsPath;
            string relative = path.StartsWith(assets, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(assets, path).Replace('\\', '/')
                : Path.GetFileName(path);
            if (!relative.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                relative += ".anim";
            db.CreateAsset(clip, relative);
        }

        GameObject? root = _model.Root ?? SelectedSceneObject();
        if (root != null)
        {
            AnimationWindowBinding.AssignClipToRoot(root, clip);
            Bind(root, clip);
        }
        else
            SetClip(clip);
    }

    private void DuplicateToEdit()
    {
        if (_model.Clip == null) return;
        var copy = AnimationWindowBinding.DuplicateClip(_model.Clip);
        var db = EditorAssetBackend.Instance;
        if (db != null && Project.Current != null)
        {
            string folder = "";
            if (!string.IsNullOrEmpty(_model.Clip.AssetPath))
                folder = Path.GetDirectoryName(_model.Clip.AssetPath)?.Replace('\\', '/') ?? "";
            string stem = copy.Name;
            string relative = string.IsNullOrEmpty(folder) ? stem + ".anim" : $"{folder}/{stem}.anim";
            db.CreateAsset(copy, relative);
        }
        if (_model.Root != null)
            AnimationWindowBinding.AssignClipToRoot(_model.Root, copy);
        SetClip(copy);
    }

    private void EnsureLayoutLoaded()
    {
        if (_layoutLoaded) return;
        _layoutLoaded = true;
        var settings = EditorSettings.Instance;
        _leftWidth = ClampLeftWidth(settings.AnimationSidebarWidth);
        _curveSplit = Math.Clamp(settings.AnimationCurveSplit, 0.15f, 0.85f);
    }

    private static float ClampLeftWidth(float width)
        => float.IsFinite(width) ? Math.Max(MinLeft, width) : InitialLeft;

    private static float FitLeftWidth(float preferredWidth, float parentWidth)
    {
        // Keep Unity's 200 px minimum on each side while the panel is wide enough;
        // narrower hosts temporarily yield space from the left column to the timeline.
        float max = Math.Max(1f, parentWidth - SplitterSize - MinRight);
        float min = Math.Min(MinLeft, max);
        return Math.Clamp(ClampLeftWidth(preferredWidth), min, max);
    }

    private void DrawVSplitter(Paper paper, float h, float parentWidth, float currentLeftWidth)
    {
        paper.Box("animclip_vsplit").Width(SplitterSize).Height(h)
            .BackgroundColor(AnimationEditorChrome.Splitter)
            .Cursor(PaperCursor.ResizeHorizontal)
            .OnDragging(e => _leftWidth = FitLeftWidth(currentLeftWidth + (float)e.Delta.X, parentWidth))
            .OnDragEnd(_ => PersistLayout());
    }

    // Vertical scroll of the left property list, mirrored into the dopesheet so both sides
    // show the same row window (row i draws at i*ChannelRowHeight - _propsScrollY).
    private float _propsScrollY;

    private void PersistLayout()
    {
        var settings = EditorSettings.Instance;
        settings.AnimationSidebarWidth = _leftWidth;
        settings.AnimationCurveSplit = _curveSplit;
        settings.Save();
    }

    private static bool Ctrl(Paper paper)
        => paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);

    private void DrawLeftPane(Paper paper, float w, float h)
    {
        bool hasKey = !ReadOnlyPropertiesHidden && _model.HasKeyframeSelection;
        int comps = AnimationClipEditorModel.ComponentCount(_model.SelectedChannel);
        float valueH = hasKey ? 22f + comps * 22f : 0f;
        float listH = Math.Max(1f, h - RulerHeight - EventHeaderHeight - valueH);

        using (paper.Column("animclip_left").Width(w).Height(h)
            .BackgroundColor(AnimationEditorChrome.Raised)
            .Enter())
        {
            DrawKeyframeHeader(paper, w);
            DrawPropertyHeader(paper, w);
            using (paper.Column("animclip_props_paint").Width(w).Height(listH).Enter())
            {
                AttachPaintRegion(paper, ref _listPaintRegion);
                if (ReadOnlyPropertiesHidden) DrawHiddenReadOnlyProperties(paper, w, listH);
                else DrawPropertyList(paper, w, listH);
            }
            if (hasKey)
                DrawKeyframeInspector(paper, w, valueH);
        }
    }

    private void DrawPropertyList(Paper paper, float w, float h)
    {
        Origami.ScrollView(paper, "animclip_props", w, h).Padding(0).Body(vp =>
        {
            _propsScrollY = vp.ScrollY;
            // Virtualize: rigged characters have hundreds of channels; materializing a Row widget for
            // every one each frame made the window crawl. Only build rows intersecting the viewport
            // and pad with fixed-height spacers so the scrollbar spans the full list.
            int first = Math.Max(0, (int)(_propsScrollY / ChannelRowHeight) - 6);
            int visible = (int)(h / ChannelRowHeight) + 12;
            int last = Math.Min(_rows.Count, first + visible);

            if (first > 0)
                paper.Box("animclip_pad_top").Width(w).Height(first * ChannelRowHeight).IsNotInteractable();

            for (int i = first; i < last; i++)
            {
                var row = _rows[i];
                bool sel = row.Kind != AnimationClipEditorModel.PropertyRowKind.Bone
                    && _model.IsPropertySelected(row);
                int idx = i;
                using (paper.Row($"animclip_pr{idx}").Width(w).Height(ChannelRowHeight)
                    .BackgroundColor(sel ? AnimationEditorChrome.Selection : AnimationEditorChrome.Raised)
                    .OnClick(0, (_, _) =>
                    {
                        if (row.Kind == AnimationClipEditorModel.PropertyRowKind.Bone)
                            _model.ToggleBoneExpanded(row.BonePath);
                        else
                        {
                            _model.SelectProperty(row);
                        }
                    })
                    .Enter())
                {
                    float indent = row.Depth * 12f;
                    if (indent > 0) paper.Box("indent").Size(indent, ChannelRowHeight).IsNotInteractable();
                    var arrow = paper.Box("foldout").Size(16, ChannelRowHeight).IsNotInteractable();
                    if (row.HasChildren) arrow.Icon(paper, EditorFoldoutIcons.Instance.GetIcon(row.Expanded, false, false, paper.DpiScale)!, System.Drawing.Color.White, size: 13);
                    float expandWidth = row.Kind == AnimationClipEditorModel.PropertyRowKind.Channel && row.HasChildren ? 24 : 0;
                    Origami.Label(paper, $"animclip_prl{idx}", row.Label).Width(Math.Max(1, w - indent - 16 - expandWidth)).Height(ChannelRowHeight).Ellipsis().Show();
                    if (row.Kind == AnimationClipEditorModel.PropertyRowKind.Channel && row.HasChildren)
                    {
                        Origami.Button(paper, $"animclip_prx{idx}", row.Expanded ? "−" : "+", () =>
                            _model.ToggleComponentsVisible(row.BonePath, row.Channel)).Ghost().Width(24).Height(16).Show();
                    }
                }
            }

            if (last < _rows.Count)
                paper.Box("animclip_pad_bottom").Width(w).Height((_rows.Count - last) * ChannelRowHeight).IsNotInteractable();
        });
    }

    private void DrawKeyframeInspector(Paper paper, float w, float h)
    {
        using (paper.Column("animclip_keyins").Width(w).Height(h).Padding(4, 2, 2, 2).Enter())
        {
            if (_showCurves || QueryDopesheet || _model.SelectedChannel is AnimationClipEditorModel.Channel.Generic or AnimationClipEditorModel.Channel.BlendShape)
            { DrawCurveKeyInspector(paper, w); return; }
            Origami.Label(paper, "animclip_kt", $"t  {_model.SelectedKeyframeTime:F3}s").Show();
            int n = AnimationClipEditorModel.ComponentCount(_model.SelectedChannel);
            string[] names = n == 4 ? new[] { "X", "Y", "Z", "W" } : new[] { "X", "Y", "Z" };
            string bone = _model.SelectedBonePath!;
            var ch = _model.SelectedChannel;
            float time = _model.SelectedKeyframeTime;
            for (int i = 0; i < n; i++)
            {
                int comp = i;
                if (!_model.TryGetKeyframeValue(bone, ch, time, comp, out float val))
                    continue;
                using (paper.Row($"animclip_kv{i}").Width(w).Height(20).ColBetween(4).Enter())
                {
                    Origami.Label(paper, $"animclip_kvl{i}", names[i]).Show();
                    Origami.NumericField(paper, $"animclip_kvv{i}", val, v =>
                    {
                        if (_model.ClipIsReadOnly) return;
                        SnapshotClip();
                        _model.SetKeyframeValue(bone, ch, time, comp, v);
                    }).Format("F3").Height(20).Show();
                }
            }
        }
    }

    private void DrawRightPane(Paper paper, float w, float h)
    {
        float eventH = EventHeaderHeight;
        float inspectH = _selectedEventIndex >= 0 ? AnimationEditorChrome.EventInspectorHeight : 0f;
        float sheetH = Math.Max(0f, h - RulerHeight - eventH - inspectH);
        float rail = _showCurves && w >= CurveScrollSize && sheetH >= CurveScrollSize ? CurveScrollSize : 0;
        float plotW = Math.Max(0, w - rail);
        _lastTimelineWidth = plotW;
        using (paper.Column("animclip_right").Width(w).Height(h).Enter())
        {
            using (paper.Column("animclip_timeline_paint").Width(w).Height(RulerHeight + eventH).Enter())
            {
                AttachPaintRegion(paper, ref _timelinePaintRegion);
                using (paper.Row("animclip_header_row").Size(w, RulerHeight + eventH).Enter())
                {
                    using (paper.Column("animclip_headers_content").Size(plotW, RulerHeight + eventH).Enter())
                    { DrawTimeRuler(paper, plotW); DrawEventTrack(paper, plotW); }
                    if (rail > 0)
                    using (paper.Box("animclip_header_padding").Size(rail, RulerHeight + eventH).BackgroundColor(AnimationEditorChrome.TimeAreaHeader).Enter())
                        paper.Box("border").PositionType(PositionType.SelfDirected).Position(-1, 0).Size(1, RulerHeight + eventH).BackgroundColor(AnimationEditorChrome.Splitter);
                }
            }
            if (_selectedEventIndex >= 0)
                DrawEventInspector(paper, w);
            using (paper.Column("animclip_sheet_paint").Width(w).Height(sheetH).Enter())
            {
                AttachPaintRegion(paper, ref _sheetPaintRegion);
                if (_showCurves)
                    DrawCurveScrollArea(paper, plotW, sheetH, rail);
                else
                    DrawDopesheetArea(paper, w, sheetH);
            }
        }
    }

    private void DrawTimeRuler(Paper paper, float width)
    {
        paper.Box("animclip_ruler")
            .Width(width).Height(RulerHeight)
            .BackgroundColor(_recording ? AnimationEditorChrome.RecordingHeader
                : _previewEnabled ? AnimationEditorChrome.PreviewModeHeader : AnimationEditorChrome.TimeAreaHeader)
            .OnHover(_ => _timelineHovered = true)
            .OnLeave(_ => _timelineHovered = false)
            .OnClick(0, (_, e) =>
            {
                ScrubTo(_model.ScreenXToTime((float)e.RelativePosition.X, width));
            })
            .OnDragStart(_ => _scrubbing = true)
            .OnDragging(e =>
            {
                _scrubbing = true;
                ScrubTo(_model.ScreenXToTime((float)e.RelativePosition.X, width));
            })
            .OnDragEnd(_ => _scrubbing = false)
            .OnScroll(e => HandleTimelineZoom(e, width))
            .OnPostLayout((handle, _) =>
            {
                _drawRulerWidth = width;
                PaintRuler(paper, ref handle);
            });
    }

    private void HandleTimelineZoom(XEngine.PaperUI.Events.ScrollEvent e, float width)
    {
        float factor = e.Delta > 0 ? 1.1f : 0.9f;
        float anchor = _model.ScreenXToTime((float)e.RelativePosition.X, width);
        _model.ZoomView(factor, anchor);
    }

    private void DrawRulerContent(Canvas canvas, Rect rect, float rulerWidth)
    {
        var font = _font ?? EditorTheme.Font;
        Float2 origin = rect.Min;
        double start = _model.ScreenXToTime(0, rulerWidth);
        double end = _model.ScreenXToTime(rulerWidth, rulerWidth);
        var ticks = new AnimationAxisTicks(start, end, rulerWidth, 3, 80, TimeTickPeriods());
        if (!ticks.IsValid) return;
        float rate = _timeTickRate;
        canvas.SetStrokeWidth(1);
        for (int level = ticks.FirstLevel; level <= ticks.LastLevel; level++)
        {
            float strength = .9f * MathF.Sqrt((float)ticks.Strength(level));
            if (strength < .01f) continue;
            // Installed timeareadark --line-color: RGB180/.85, modulated by strength/.5.
            canvas.SetStrokeColor(new Color32(180, 180, 180, (byte)(255 * Math.Min(1, strength * 2 * .85f))));
            var minor = ticks.Ticks(level);
            for (int i = 0; i < minor.Count; i++)
            {
                if (level < ticks.LastLevel && minor.OnHigherLevel(i, ticks.GetPeriod(level + 1))) continue;
                double t = minor.Value(i); if (t < 0) continue;
                float x = origin.X + _model.TimeToScreenX((float)(Math.Round(t * rate) / rate), rulerWidth);
                canvas.BeginPath(); canvas.MoveTo(x, origin.Y + RulerHeight);
                canvas.LineTo(x, origin.Y + RulerHeight * (1 - .7f * strength)); canvas.Stroke();
            }
        }
        var format = TimeFormat;
        float labelSpacing = format == AnimationTimeFormat.TimeCode
            ? AnimationTimecode.RulerLabelSpacing(end, rate) : 40;
        var labels = ticks.Labels(labelSpacing);
        for (int i = 0; i < labels.Count; i++)
        {
            double t = Math.Round(labels.Value(i) * rate) / rate; if (t < 0) continue;
            float x = origin.X + _model.TimeToScreenX((float)t, rulerWidth);
            if (font != null)
            {
                string label = format == AnimationTimeFormat.TimeCode ? AnimationTimecode.Format(t, rate, 2)
                    : format == AnimationTimeFormat.Frames ? Math.Round(t * rate).ToString("0")
                    : t.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                canvas.DrawText(label, x + 3, origin.Y + 3, AnimationEditorChrome.Text32, 10f, font);
            }
        }

        float px = origin.X + _model.TimeToScreenX((float)_playbackTime, rulerWidth);
        canvas.SetStrokeColor(PlayheadColor);
        canvas.BeginPath();
        canvas.MoveTo(px, origin.Y);
        canvas.LineTo(px, origin.Y + RulerHeight);
        canvas.Stroke();
    }

    private void DrawDopesheetArea(Paper paper, float width, float height)
    {
        paper.Box("animclip_dopesheet").Width(width).Height(height)
            .BackgroundColor(AnimationEditorChrome.Canvas)
            .OnHover(_ => _timelineHovered = true)
            .OnLeave(_ => _timelineHovered = false)
            .OnClick(0, (_, e) => HandleDopesheetClick((float)e.RelativePosition.X, (float)e.RelativePosition.Y, width, paper))
            .OnDragStart(e => HandleDopesheetDragStart(e.StartPosition.X - e.ElementRect.Min.X,
                e.StartPosition.Y - e.ElementRect.Min.Y, width, paper))
            .OnDragging(e => HandleDopesheetDragging((float)e.RelativePosition.X, (float)e.RelativePosition.Y, width, paper))
            .OnDragEnd(_ =>
            {
                if (_marquee)
                    CommitMarquee(width);
                CompleteSheetQueryDrag();
                _draggingKey = false;
                _dragUndoArmed = false;
                _marquee = false;
            })
            .OnScroll(e => HandleTimelineZoom(e, width))
            .OnPostLayout((handle, _) =>
            {
                _drawSheetWidth = width;
                _drawSheetHeight = height;
                PaintDopesheet(paper, ref handle);
            });
    }

    private float PickRadiusSeconds(float timelineWidth)
    {
        float a = _model.ScreenXToTime(0f, timelineWidth);
        float b = _model.ScreenXToTime(DiamondRadiusPx, timelineWidth);
        float r = b - a;
        if (r < 0f) r = -r;
        return Math.Max(r, 1e-4f);
    }

    private void HandleDopesheetClick(float relX, float relY, float width, Paper paper)
    {
        if (_showCurves) return;
        if (_skipNextClick) { _skipNextClick = false; return; }
        if (_model.Clip == null || !TryRowAt(relY, out var row))
        {
            if (!Ctrl(paper))
                _model.ClearKeyframeSelection();
            return;
        }
        if (row.Kind == AnimationClipEditorModel.PropertyRowKind.Bone)
            return;

        float time = _model.ScreenXToTime(relX, width);
        float radius = PickRadiusSeconds(width);
        if (QueryDopesheet)
        {
            if (TryHitQueryRow(row, time, radius, out float hit)) SelectQueryRowTime(row, hit, Ctrl(paper));
            else if (!Ctrl(paper)) AddCurveKeys(QueryRowBindings(row), time);
            return;
        }
        if (_model.TryHitKeyframe(row.BonePath, row.Channel, time, radius, out int keyIndex, out float keyTime, row.TypeName, row.Property))
        {
            _model.SelectKeyframe(row.BonePath, row.Channel, keyIndex, keyTime, row.Component, Ctrl(paper), row.TypeName, row.Property);
            return;
        }

        if (Ctrl(paper) || _model.ClipIsReadOnly) return;
        SnapshotClip();
        if (row.Channel == AnimationClipEditorModel.Channel.Generic) _model.AddGenericProperty(row.BonePath, row.TypeName, row.Property, _model.SnapToFrame(time));
        else if (row.Channel == AnimationClipEditorModel.Channel.BlendShape) _model.AddBlendShapeProperty(row.BonePath, row.Property, _model.SnapToFrame(time));
        else _model.AddKeyframe(row.BonePath, row.Channel, _model.SnapToFrame(time));
    }

    private void HandleDopesheetDragStart(float relX, float relY, float width, Paper paper)
    {
        if (_showCurves) return;
        _marquee = false;
        _draggingKey = false;
        if (_model.Clip == null) return;
        float time = _model.ScreenXToTime(relX, width);
        float radius = PickRadiusSeconds(width);
        if (QueryDopesheet)
        {
            if (TryRowAt(relY, out var queryRow) && queryRow.Kind != AnimationClipEditorModel.PropertyRowKind.Bone
                && TryHitQueryRow(queryRow, time, radius, out float hit))
            {
                SelectQueryRowTime(queryRow, hit, Ctrl(paper), false); _dragKeyFromTime = hit;
                BeginSheetQueryDrag(); return;
            }
            BeginQueryMarquee(relX, relY, Ctrl(paper)); return;
        }
        if (TryRowAt(relY, out var row)
            && row.Kind != AnimationClipEditorModel.PropertyRowKind.Bone
            && _model.TryHitKeyframe(row.BonePath, row.Channel, time, radius, out int keyIndex, out float keyTime, row.TypeName, row.Property))
        {
            bool additive = Ctrl(paper);
            if (!_model.IsKeySelected(row.BonePath, row.Channel, keyTime, row.TypeName, row.Property))
                _model.SelectKeyframe(row.BonePath, row.Channel, keyIndex, keyTime, row.Component, additive, row.TypeName, row.Property);
            _draggingKey = true;
            _dragKeyFromTime = keyTime;
            _dragUndoArmed = false;
            return;
        }
        _marquee = true;
        _marqueeAdditive = Ctrl(paper);
        _marqueeX0 = _marqueeX1 = relX;
        _marqueeY0 = _marqueeY1 = relY;
    }

    private void HandleDopesheetDragging(float relX, float relY, float width, Paper paper)
    {
        if (_showCurves) return;
        if (_marquee)
        {
            _marqueeX1 = relX;
            _marqueeY1 = relY;
            return;
        }
        if (QueryDopesheet)
        {
            if (!_draggingKey) return;
            float next = Math.Max(0, _model.ScreenXToTime(relX, width));
            if (!Ctrl(paper)) next = _model.SnapToFrame(next);
            MoveSheetQueryKeys(next - _dragKeyFromTime); return;
        }
        if (!_draggingKey || _model.SelectedKeys.Count == 0 || _model.ClipIsReadOnly) return;
        if (!_dragUndoArmed)
        {
            SnapshotClip();
            _dragUndoArmed = true;
        }
        float toTime = _model.ScreenXToTime(relX, width);
        if (toTime < 0f) toTime = 0f;
        bool snap = !Ctrl(paper);
        if (snap) toTime = _model.SnapToFrame(toTime);
        float from = _dragKeyFromTime;
        float delta = toTime - from;
        if (_model.MoveSelectedKeys(delta, snap))
            _dragKeyFromTime = _model.SelectedKeyframeTime;
    }

    private void CommitMarquee(float width)
    {
        if (QueryDopesheet && !QueryMarqueeValid) return;
        _skipNextClick = true;
        int r0 = RowIndexAt(_marqueeY0);
        int r1 = RowIndexAt(_marqueeY1);
        float t0 = _model.ScreenXToTime(_marqueeX0, width);
        float t1 = _model.ScreenXToTime(_marqueeX1, width);
        if (QueryDopesheet) MarqueeQueryRows(r0, r1, t0, t1, _marqueeAdditive);
        else _model.MarqueeSelect(_rows, r0, r1, t0, t1, _marqueeAdditive);
    }

    private int RowIndexAt(float relY)
    {
        int i = (int)((relY + _propsScrollY) / ChannelRowHeight);
        if (i < 0) i = 0;
        if (i >= _rows.Count) i = _rows.Count - 1;
        return i;
    }

    private bool TryRowAt(float relY, out AnimationClipEditorModel.PropertyRow row)
    {
        int i = (int)((relY + _propsScrollY) / ChannelRowHeight);
        if (i < 0 || i >= _rows.Count)
        {
            row = default;
            return false;
        }
        row = _rows[i];
        return true;
    }

    private bool _curveOverlayAll;

    public bool CurveOverlayAll
    {
        get => _curveOverlayAll;
        set { if (_curveOverlayAll == value) return; CompleteCurveDrag(); _curveContextEpoch++; _curveOverlayAll = value; _model.BumpVisual(); }
    }

    private void DrawCurveArea(Paper paper, float width, float height)
    {
        if (height <= 0) return;
        using (paper.Column("animclip_curvewrap").Width(width).Height(height).Enter())
        {
            float bodyH = height;
            paper.Box("animclip_curves").Width(width).Height(bodyH).Clip()
                .BackgroundColor(AnimationEditorChrome.Canvas)
                .OnHover(_ => _timelineHovered = true)
                .OnLeave(_ => _timelineHovered = false)
                .OnClick(0, (_, e) => HandleCurveClick((float)e.RelativePosition.X, (float)e.RelativePosition.Y, width, bodyH))
                .OnDragStart(e => HandleCurveDragStart(e.StartPosition.X - e.ElementRect.Min.X,
                    e.StartPosition.Y - e.ElementRect.Min.Y, width, bodyH))
                .OnDragging(e => HandleCurveDragging((float)e.RelativePosition.X, (float)e.RelativePosition.Y, width, bodyH, paper))
                .OnDragEnd(_ => CompleteCurveDrag())
                .OnRightClick(_ =>
                {
                    if (_showCurves) OpenCurveContextMenu(paper);
                })
                .OnScroll(e => HandleCurveZoom(e, width, bodyH, paper))
                .OnPostLayout((handle, _) =>
                {
                    _drawCurveWidth = width;
                    _drawCurveHeight = bodyH;
                    PaintCurves(paper, ref handle);
                });
        }
    }


    private void DrawDopesheetContent(Canvas canvas, Rect rect, float width, float height)
    {
        Float2 origin = rect.Min;

        canvas.SaveState();
        canvas.IntersectScissor((float)origin.X, (float)origin.Y, width, height);

        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            float y = origin.Y + i * ChannelRowHeight - _propsScrollY;
            if (y + ChannelRowHeight <= origin.Y) continue;
            if (y > origin.Y + height) break;

            bool alt = i % 2 == 0;
            Color32 rowBg = alt ? AnimationEditorChrome.RowEven32 : AnimationEditorChrome.RowOdd32;
            canvas.RectFilled(origin.X, y, width, ChannelRowHeight - 1f, rowBg);

            float pad = Math.Max(AnimationClipEditorModel.KeyTimeEpsilon,
                (_model.ViewEndTime - _model.ViewStartTime) * 0.02f);
            FillDopesheetTimes(row, _rowTimes, _model.ViewStartTime - pad, _model.ViewEndTime + pad);
            float rowCenterY = y + ChannelRowHeight * 0.5f;
            float diamondR = row.Kind == AnimationClipEditorModel.PropertyRowKind.Bone ? 2.5f : 3.5f;
            for (int k = 0; k < _rowTimes.Count; k++)
            {
                float t = _rowTimes[k];
                float x = origin.X + _model.TimeToScreenX(t, width);
                if (x < origin.X || x > origin.X + width) continue;
                bool sel = row.Kind != AnimationClipEditorModel.PropertyRowKind.Bone
                           && IsDopesheetRowSelected(row, t);
                canvas.SetFillColor(sel ? AnimationEditorChrome.Selection32 : AnimationEditorChrome.Keyframe32);
                DrawDiamond(canvas, x, rowCenterY, diamondR);
            }
        }

        if (_marquee)
        {
            float x = origin.X + Math.Min(_marqueeX0, _marqueeX1);
            float y = origin.Y + Math.Min(_marqueeY0, _marqueeY1);
            float mw = Math.Abs(_marqueeX1 - _marqueeX0);
            float mh = Math.Abs(_marqueeY1 - _marqueeY0);
            canvas.RectFilled(x, y, mw, mh, new Color32(44, 93, 135, 40));
            canvas.SetStrokeColor(AnimationEditorChrome.Selection32);
            canvas.SetStrokeWidth(1f);
            canvas.BeginPath();
            canvas.Rect(x, y, mw, mh);
            canvas.Stroke();
        }

        float px = origin.X + _model.TimeToScreenX((float)_playbackTime, width);
        canvas.SetStrokeColor(PlayheadColor);
        canvas.SetStrokeWidth(1.5f);
        canvas.MoveTo(px, origin.Y);
        canvas.LineTo(px, origin.Y + height);
        canvas.Stroke();

        canvas.RestoreState();
    }

    private static void DrawDiamond(Canvas canvas, float cx, float cy, float r)
    {
        // Fill preserves the path; each key must not refill all preceding keys.
        canvas.BeginPath();
        canvas.MoveTo(cx, cy - r);
        canvas.LineTo(cx + r, cy);
        canvas.LineTo(cx, cy + r);
        canvas.LineTo(cx - r, cy);
        canvas.ClosePath();
        canvas.Fill();
    }

    private void SnapshotClip()
    {
        if (_model.Clip != null && !_model.ClipIsReadOnly)
            Undo.Snapshot(_model.Clip);
    }

    private void SaveClip()
    {
        Undo.CommitNumericEdits();
        CompleteCurveDrag();
        CompleteEventDrag();
        var clip = _model.Clip;
        if (clip == null || _model.ClipIsReadOnly) return;
        try
        {
            if (clip.AssetID != Guid.Empty)
            {
                var entry = EditorAssetBackend.Instance?.GetEntry(clip.AssetID);
                if (entry != null && AnimationAssetEditorUtil.Save(clip, entry))
                {
                    Runtime.Debug.Log($"[Animation] Saved clip {entry.Path}");
                    return;
                }
            }

            string? path = clip.AssetPath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                var echo = Serializer.Serialize(clip, TypeMode.Aggressive);
                echo.WriteToString(new FileInfo(path));
                Runtime.Debug.Log($"[Animation] Saved clip to {path}");
            }
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogError($"[Animation] Save failed: {ex.Message}");
        }
    }
}
