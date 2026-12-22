using System;
using System.Drawing;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private int _toolbarBindingVersion;
    private int _sampleRateContextVersion;
    private object? _toolbarMenuToken;
    private static readonly int[] SampleRatePresets = { 24, 25, 30, 50, 60 };

    public bool ShowSampleRate
    {
        get => EditorSettings.Instance.AnimationShowSampleRate;
        set
        {
            var settings = EditorSettings.Instance;
            if (settings.AnimationShowSampleRate == value) return;
            settings.AnimationShowSampleRate = value; settings.Save();
            _model.BumpVisual();
        }
    }

    private bool CanUseAnimationOptions => _model.Clip is { IsDisposed: false } && _model.Root is not { IsDisposed: true };

    private void DrawToolbarOptions(Paper paper)
    {
        bool enabled = CanUseAnimationOptions;
        if (!enabled) CloseToolbarMenu();
        var options = paper.Row("animclip_options").Size(26, ToolbarHeight)
            .BackgroundColor(Color.Transparent)
            .Tooltip("Animation options");
        if (enabled) options.Hovered.BackgroundColor(Color.FromArgb(70, 70, 70)).End().OnClick(0, (_, _) => OpenToolbarOptions(paper));
        else options.IsNotInteractable();
        using var scope = options.Enter();
        paper.Box("animclip_options_border").Size(1, ToolbarHeight)
            .BackgroundColor(Color.FromArgb(35, 35, 35)).IsNotInteractable();
        paper.Box("animclip_options_icon").Size(25, ToolbarHeight).IsNotInteractable()
            .Icon(paper, AnimationIcons.Options, AnimationIcons.ChromeInk(enabled ? 255 : 128), size: 16);
    }

    private void CloseToolbarMenu()
    {
        if (_toolbarMenuToken != null) ContextMenu.CloseOwned(_toolbarMenuToken);
        _toolbarMenuToken = null;
    }

    private void OpenToolbarOptions(Paper paper)
    {
        if (!CanUseAnimationOptions) return;
        var clip = _model.Clip; var root = _model.Root;
        // Native menus snapshot their checked/enabled arrays when opened. Keep those reads
        // independent of a later disposal; action guards still recheck the live capability.
        float menuRate = clip!.FrameRate;
        bool writable = !_model.ClipIsReadOnly && !AnimationWindowBinding.IsReadOnlyClip(clip) && !XEngine.Runtime.Application.IsPlaying;
        int version = _toolbarBindingVersion;
        var token = new object(); _toolbarMenuToken = token;
        Action Guard(Action action) => () =>
        {
            if (ReferenceEquals(_toolbarMenuToken, token) && ContextMenu.IsDispatchingFor(token)
                && version == _toolbarBindingVersion && ReferenceEquals(clip, _model.Clip)
                && ReferenceEquals(root, _model.Root) && clip is { IsDisposed: false }
                && root is not { IsDisposed: true }) action();
        };
        ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
        {
            b.Item("Frames", Guard(() => TimeFormat = AnimationTimeFormat.Frames), on: TimeFormat == AnimationTimeFormat.Frames);
            b.Item("Time Code", Guard(() => TimeFormat = AnimationTimeFormat.TimeCode), on: TimeFormat == AnimationTimeFormat.TimeCode);
            b.Item("Seconds", Guard(() => TimeFormat = AnimationTimeFormat.Seconds), on: TimeFormat == AnimationTimeFormat.Seconds);
            b.Separator();
            b.Item("Show Sample Rate", Guard(() => ShowSampleRate = !ShowSampleRate), on: ShowSampleRate);
            b.Submenu("Set Sample Rate", sub =>
            {
                foreach (int rate in SampleRatePresets)
                    sub.Item(rate.ToString(System.Globalization.CultureInfo.InvariantCulture), Guard(() => SampleRate = rate),
                        enabled: writable, on: menuRate == rate);
            }, enabled: writable);
            b.Separator();
            b.Item("Show Read-only Properties", Guard(() => ShowReadOnlyProperties = !ShowReadOnlyProperties), on: ShowReadOnlyProperties);
            b.Item("Enable Query Builder", Guard(() => EnableQueryBuilder = !EnableQueryBuilder), on: EnableQueryBuilder);
            // Explicit XEngine extension. Unity's OptionsButton has no Save command.
            b.Separator();
            b.Item("Save Clip", Guard(() =>
            {
                if (clip is { IsDisposed: false } && !_model.ClipIsReadOnly && !XEngine.Runtime.Application.IsPlaying)
                    SaveClip();
            }), enabled: writable);
        });
    }

    private void ChangeSampleRate(float rate)
    {
        if (!CanUseAnimationOptions || _model.ClipIsReadOnly || XEngine.Runtime.Application.IsPlaying) return;
        CompleteCurveDrag(); CompleteEventDrag(); CancelScrollView();
        var clip = _model.Clip!;
        if (!AnimationSampleRateEdit.TryCreate(clip, rate, (float)_playbackTime, out var edit) || !edit!.Apply(true)) return;
        RefreshAfterSampleRate(edit.AfterTime);
        var window = new WeakReference<AnimationClipWindow>(this);
        var target = new WeakReference<XEngine.Runtime.AnimationClip>(clip);
        var root = _model.Root == null ? null : new WeakReference<XEngine.Runtime.GameObject>(_model.Root);
        int context = _sampleRateContextVersion;
        bool ownsClock = true;
        void Restore(bool forward)
        {
            if (!edit.Apply(forward)) return;
            if (window.TryGetTarget(out var live) && target.TryGetTarget(out var asset) && ReferenceEquals(live._model.Clip, asset))
            {
                // Asset history survives rebinding and seeking. Historical window time does
                // not: only restore it while this gesture still owns the same clock/context.
                ownsClock &= context == live._sampleRateContextVersion
                    && (root == null ? live._model.Root == null : root.TryGetTarget(out var boundRoot)
                        && !boundRoot.IsDisposed && ReferenceEquals(boundRoot, live._model.Root))
                    && (float)live._playbackTime == (forward ? edit.BeforeTime : edit.AfterTime);
                live.RefreshAfterSampleRate(ownsClock ? (forward ? edit.AfterTime : edit.BeforeTime) : (float)live._playbackTime);
            }
            else ownsClock = false;
        }
        Undo.RegisterAssetAction("Set Animation Sample Rate", () => Restore(false), () => Restore(true));
    }

    private void RefreshAfterSampleRate(float time)
    {
        ClearCurveBindings();
        _draggingKey = false; _draggingTangent = 0; _dragUndoArmed = false; _scrubbing = false;
        _marquee = false; _marqueeAdditive = false; _skipNextClick = false;
        _toolbarBindingVersion++;
        _model.ClearKeyframeSelection(); _model.BumpContent(); _model.BumpVisual();
        _playbackTime = Math.Min(time, _model.Clip!.Duration);
        _lastFrameTime = DateTime.UtcNow;
        if (_previewEnabled) SyncScenePreview();
    }
}
