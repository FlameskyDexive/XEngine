// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.TwoD.Animation;

/// <summary>Author sprite tracks for the AnimationClip assets and Animator2D.</summary>
public sealed partial class SpriteAnimationWindow : DockPanel
{
    private readonly SpriteAnimationSession _session = new();
    private static readonly Animator2DMode[] Modes = Enum.GetValues<Animator2DMode>();
    private Animator2DMode _mode = Animator2DMode.Auto;
    private GameObject? _actor;
    private string? _actorName;
    private string _bindText = "";
    private string _hint = "";
    private DialogModal? _closing;
    private bool _discard, _playing, _onion;
    private long _started;
    private float _startFrame;
    private readonly Action<float> _setMs, _setFps;
    private readonly Action<string> _rename;
    private readonly Action<Animator2DMode> _setMode;

    public SpriteAnimationWindow()
    {
        _setMs = ms => { _playing = false; _session.SetMilliseconds(ms); };
        _setFps = fps => { _playing = false; _session.Retime(fps); };
        _rename = name => _session.Rename(name);
        _setMode = mode => _mode = mode;
        _drawSheet = DrawSheet;
        _drawTimeline = DrawTimeline;
        _drawPreview = DrawPreview;
        _drawList = DrawList;
    }

    public override string Title => "Sprite Animation";
    public override Float2 MinimumSize => new(720, 400);
    public int AnimationCount => _session.Clips.Length;
    public int FrameCount => _session.Current.Frames.Length;

    [MenuItem("Window/2D/Sprite Animation", priority: 41)]
    public static void Open() => EditorApplication.Instance?.OpenPanel(typeof(SpriteAnimationWindow));

    private static string Ui(string zh, string en)
        => EditorSettings.Instance.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;

    public override bool CanClose(Action retryClose)
    {
        if (_discard || !Array.Exists(_session.Clips, static c => c.Dirty)) return true;
        if (_closing != null && Modal.Contains(_closing)) return false;
        var dialog = new DialogModal
        {
            Title = Title,
            Width = 430,
            DrawContent = paper => Origami.Label(paper, "sa_warn", Ui("尚有未保存的动画。要放弃编辑吗？",
                "Discard unsaved sprite animations?")).Show()
        };
        dialog.Button(Ui("放弃编辑", "Discard"), () =>
        {
            Modal.Remove(dialog);
            _discard = true;
            retryClose();
        });
        dialog.Button(Ui("继续编辑", "Keep editing"), () => Modal.Remove(dialog), OrigamiVariant.Primary);
        _closing = dialog;
        ShowDialog(dialog);
        return false;
    }

    private void ShowDialog(DialogModal dialog)
        => Modal.Push(dialog, EditorApplication.Instance?.Workspace.FindOwner(this)?.Paper);

    private enum Command
    {
        Add, Sheet, OpenClip, Undo, Redo, Save, SaveCopy, SaveAll, OpenActor, Bind,
        New, Clone, Close, Play, Previous, Next, Loop, Onion, Copy, Delete, Reverse, PingPong,
        AddAll, CloseSheet, Events, FitSheet, ZoomIn, ZoomOut
    }

    private void Execute(Command command, bool confirmedDuration = false)
    {
        if (Application.IsPlaying) return;
        _hint = "";
        bool wasPlaying = _playing;
        _playing = false;
        try
        {
            if (!confirmedDuration && DurationDialog(command) is { } dialog)
            {
                ShowDialog(dialog);
                return;
            }
            switch (command)
            {
                case Command.Add: AddSelection(); break;
                case Command.Sheet: Browse(typeof(Texture2D)); break;
                case Command.OpenClip: Browse(typeof(AnimationClip)); break;
                case Command.Undo: _session.History(false); break;
                case Command.Redo: _session.History(true); break;
                case Command.Save: SaveCurrent(false); break;
                case Command.SaveCopy: SaveCurrent(true); break;
                case Command.Events: OpenEvents(); break;
                case Command.SaveAll: SaveClips(); break;
                case Command.OpenActor:
                    if (_actor is { IsDisposed: false }) OpenActor(_actor);
                    break;
                case Command.Bind:
                    if (_actor is { IsDisposed: false }) SaveClips(_actor);
                    break;
                case Command.New: _session.NewClip(false); break;
                case Command.Clone: _session.NewClip(true); break;
                case Command.Close: _session.RemoveClip(); break;
                case Command.Play:
                    _playing = !wasPlaying && FrameCount > 0;
                    if (_playing)
                    {
                        if (_session.Frame == FrameCount - 1) _session.SelectFrame(0);
                        _startFrame = _session.FrameStart;
                        _started = Stopwatch.GetTimestamp();
                    }
                    break;
                case Command.Previous: _session.SelectFrame(_session.Frame - 1, Input.IsShiftPressed); break;
                case Command.Next: _session.SelectFrame(_session.Frame + 1, Input.IsShiftPressed); break;
                case Command.Loop: _session.ToggleLoop(); _playing = wasPlaying; break;
                case Command.Onion: _onion = !_onion; _playing = wasPlaying; break;
                case Command.Copy: _session.DuplicateFrame(); break;
                case Command.Delete: _session.DeleteFrame(); break;
                case Command.Reverse: _session.Reverse(); break;
                case Command.PingPong: _session.PingPong(); break;
                case Command.AddAll: _session.Append(_slices, Input.IsShiftPressed); break;
                case Command.CloseSheet: CloseSheet(); break;
                case Command.FitSheet: ResetSheetView(); _playing = wasPlaying; break;
                case Command.ZoomIn: ZoomSheet(1.25f, _sheetViewport * .5f); _playing = wasPlaying; break;
                case Command.ZoomOut: ZoomSheet(.8f, _sheetViewport * .5f); _playing = wasPlaying; break;
            }
            RevealSelection();
        }
        catch (Exception error) { _hint = error.Message; }
    }

    private void Button(Paper paper, string id, Command command, string text, float width,
        bool active = false, bool enabled = true, string? tip = null)
    {
        var box = paper.Box(id).Size(width, 25).Rounded(4).Clip()
            .BackgroundColor(!enabled ? EditorTheme.Glass : active ? EditorTheme.Selected : EditorTheme.Hover)
            .Text(text, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSize)
            .TextColor(enabled ? EditorTheme.Ink500 : EditorTheme.Ink300).Alignment(TextAlignment.MiddleCenter);
        if (enabled) box.OnClick((this, command), static (state, e) =>
        {
            if (e.Button == PaperMouseBtn.Left) state.Item1.Execute(state.command);
        });
        if (tip != null) box.Tooltip(tip);
    }

    private static void Caption(Paper paper, string id, string text, float width)
    {
        paper.Box(id).Size(width, 25).Clip().Text(text, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        if (Application.IsPlaying)
        {
            _playing = false;
            Origami.Label(paper, "sa_exit", Ui("请停止运行后编辑动画。", "Stop Play mode to edit animations.")).Show();
            return;
        }

        FinishSlicing();
        if (Selection.ActiveObject is GameObject { IsDisposed: false } go) _actor = go;
        if (_actor is not { IsDisposed: false } || !ReferenceEquals(_actor.Scene, Scene.Current)) _actor = null;
        if (_playing && _session.Duration > 0)
        {
            double elapsed = _startFrame + Stopwatch.GetElapsedTime(_started).TotalSeconds;
            if (_session.Current.Loop) elapsed %= _session.Duration;
            else if (elapsed >= _session.Duration) _playing = false;
            _session.SelectFrame(_session.FrameAt((float)elapsed));
            RevealSelection();
            if (_playing) EditorApplication.Instance?.RequestContinuousRedraw(this);
        }

        using (paper.Box("sa_panel").Size(width, height).Clip().Enter())
        {
            if (paper.IsParentHovered && DragDrop.Payload is AssetDragPayload payload)
            {
                if (DragDrop.IsDragging) DragDrop.SetVisualMode(paper, DragVisualMode.Link);
                if (DragDrop.IsDropFrameFor(paper))
                {
                    DragDrop.EndDrag();
                    ExecuteImport(payload.AssetGuids);
                }
            }

            Toolbar(paper, width);
            float center = Math.Max(105, height - 212);
            using (paper.Row("sa_body").Size(width, center).ChildLeft(6).RowBetween(6).Enter())
            {
                ClipList(paper, center);
                float view = width - 188;
                bool sheet = _slices.Count > 0;
                float preview = sheet ? Math.Max(120, view * .38f) : view;
                using (paper.Box("sa_preview").Size(preview, center).Rounded(5).Clip()
                    .BackgroundColor(EditorTheme.Toolbar).Enter()) paper.Draw(_drawPreview);
                if (sheet) SheetPanel(paper, view - preview - 6, center);
            }
            Timeline(paper, width);
            string hint = DragDrop.IsDragging ? Ui("松开添加帧或动画", "Drop frames or animations here") :
                _hint.Length > 0 ? _hint : Ui("拖入 Sprite、切片图集、Aseprite 或动画。按住 Shift 插入到当前帧前。",
                    "Drop sprites, a sheet, Aseprite or clips. Hold Shift to insert before the current frame.");
            Caption(paper, "sa_status", hint, width);
        }
    }

    private void Toolbar(Paper paper, float width)
    {
        bool any = FrameCount > 0;
        bool hasClips = any || Array.Exists(_session.Clips, static clip => clip.Frames.Length != 0);
        using (paper.Row("sa_assets").Size(width, 36).ChildTop(5).ChildLeft(6).RowBetween(5).Enter())
        {
            Button(paper, "sa_add", Command.Add, Ui("添加所选", "Add Selection"), 104, true,
                tip: Ui("按住 Shift 将精灵插入到当前帧前", "Hold Shift to insert sprites before the current frame"));
            Button(paper, "sa_atlas", Command.Sheet, Ui("添加图集", "Sheet..."), 76);
            Button(paper, "sa_open", Command.OpenClip, Ui("打开动画", "Open Clip"), 79);
            Button(paper, "sa_undo", Command.Undo, Ui("撤销", "Undo"), 49, enabled: _session.CanUndo);
            Button(paper, "sa_redo", Command.Redo, Ui("重做", "Redo"), 49, enabled: _session.CanRedo);
            Button(paper, "sa_save", Command.Save, Ui("保存片段", "Save Clip"), 80, true, any,
                Ui("导入的只读动画将另存为 .anim", "Imported read-only clips are saved as editable .anim files"));
            Button(paper, "sa_saveas", Command.SaveCopy, Ui("另存为", "Save Copy"), 82, enabled: any);
            Button(paper, "sa_save_all", Command.SaveAll, Ui("保存全部", "Save All"), 68, enabled: hasClips,
                tip: Ui("保存全部非空片段，保留未修改的源引用", "Save all nonempty clips and retain unchanged source references"));
            Button(paper, "sa_open_actor", Command.OpenActor, Ui("读取角色", "From Actor"), width - 640, enabled: _actor is not null,
                tip: Ui("读取选中角色的动画列表和移动预设", "Load the actor's clips and movement preset"));
        }
        using (paper.Row("sa_edit").Size(width, 36).ChildTop(3).ChildLeft(6).RowBetween(5).Enter())
        {
            Origami.TextField(paper, "sa_name", _session.Current.Name, _rename).Width(width - 516).Height(25).Show();
            Caption(paper, "sa_fps_label", "FPS", 28);
            Origami.NumericField<float>(paper, "sa_fps", _session.Current.Fps, _setFps).Width(56).Height(25).Show();
            Button(paper, "sa_loop", Command.Loop, Ui("循环", "Loop"), 53, _session.Current.Loop);
            Origami.Dropdown(paper, "sa_mode", _mode, _setMode, Modes).Width(117).Height(25).Show();
            if (_actorName != _actor?.Name)
            {
                _actorName = _actor?.Name;
                _bindText = Ui("保存并绑定  ", "Save & Bind  ") + _actorName;
            }
            Button(paper, "sa_bind", Command.Bind, _actor is null ? Ui("请选择角色", "Select an actor") :
                _bindText, 221, _actor is not null, _actor is not null && hasClips,
                Ui("切换角色至片段播放，将所有非空动画绑定至 Animator2D。场景变更可撤销。",
                    "Switch the actor to clip playback and bind all nonempty clips to Animator2D. You can undo the scene change."));
        }
    }
}
