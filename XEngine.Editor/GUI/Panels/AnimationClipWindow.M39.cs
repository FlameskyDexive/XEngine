// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Editor.Theming;
using XEngine.Runtime;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private bool _recording;
    private bool _previewEnabled;
    private double _timeFieldTextTime = double.NaN;
    private float _timeFieldTextRate;
    private AnimationTimeFormat _timeFieldTextFormat;
    private string _timeFieldText = "";
    private float? _lastAddEventTime;
    private KeyCode _playbackShortcutKeyCode = KeyCode.Unknown;
    private PaperKey _playbackShortcutPaperKey;
    private bool _playbackShortcutKeyMapped;

    /// <summary>Scene sampling mode, independent of the transport's playing state.</summary>
    public bool IsPreviewEnabled
    {
        get => _previewEnabled;
        set
        {
            if (value && (_model.Clip == null || _model.Root == null || Application.IsPlaying)) return;
            _previewEnabled = value;
            if (!value)
            {
                _isPlaying = false;
                StopRecordingSession();
                AnimationPreviewSession.Instance.Stop();
                PublishContinuousPresent(false, ref _countedContinuous);
            }
            else if (!_recording)
                SyncScenePreview();
        }
    }

    private void SyncScenePreview()
    {
        if (_previewEnabled && _model.Root != null && !_recording)
            AnimationPreviewSession.Instance.Sync(_model.Clip, (float)_playbackTime, _model.Root);
    }

    public bool IsPreviewPlaying
    {
        get => _isPlaying;
        set
        {
            if (value)
            {
                if (_model.Clip == null || _model.Root == null || Application.IsPlaying) return;
                IsRecording = false;
                IsPreviewEnabled = true;
                _lastFrameTime = DateTime.UtcNow;
            }
            _isPlaying = value;
            PublishContinuousPresent(value || _recording, ref _countedContinuous);
        }
    }

    public bool IsRecording
    {
        get => _recording;
        set
        {
            if (value == _recording) return;
            if (value)
            {
                if (_model.Clip == null || _model.Root == null || _model.ClipIsReadOnly || Application.IsPlaying)
                    return;
                _isPlaying = false;
                _previewEnabled = true;
                _recording = true;
                AnimationPreviewSession.Instance.Stop();
                AnimationRecording.Instance.Begin(_model.Root, _model.Clip);
            }
            else
            {
                StopRecordingSession();
            }
        }
    }

    public bool ShowTimeInFrames
    {
        get => TimeFormat == AnimationTimeFormat.Frames;
        set => TimeFormat = value ? AnimationTimeFormat.Frames : AnimationTimeFormat.Seconds;
    }

    public AnimationTimeFormat TimeFormat
    {
        get => EditorSettings.Instance.AnimationTimeFormat is AnimationTimeFormat.TimeCode or AnimationTimeFormat.Seconds
            ? EditorSettings.Instance.AnimationTimeFormat : AnimationTimeFormat.Frames;
        set
        {
            if (value is < AnimationTimeFormat.Frames or > AnimationTimeFormat.Seconds || TimeFormat == value) return;
            EditorSettings.Instance.AnimationTimeFormat = value;
            EditorSettings.Instance.Save(); _model.BumpVisual();
        }
    }

    /// <summary>★ M45 — Scrub the playhead and sample preview at <paramref name="time"/> seconds.</summary>
    public void ScrubTo(float time)
    {
        float duration = _model.Clip?.Duration ?? 0f;
        if (!float.IsFinite(duration) || duration <= 0f) duration = 0f;
        time = float.IsFinite(time) ? Math.Clamp(time, 0f, duration) : 0f;
        _isPlaying = false;
        bool changed = _playbackTime != time;
        _playbackTime = time;
        if (changed && !_recording) IsPreviewEnabled = true;
        else SyncScenePreview();
    }

    public float? LastAddEventTime => _lastAddEventTime;

    public int PlaybackFrame
    {
        get => AnimationFrameTime.Frame((float)_playbackTime, _model.FrameRate, nearest: true);
        set
        {
            float t = AnimationFrameTime.Seconds(value, _model.FrameRate);
            ScrubTo(t);
        }
    }

    public float SampleRate
    {
        get => _model.FrameRate;
        set => ChangeSampleRate(value);
    }

    public bool GoToPrevKey()
    {
        if (!_model.TryFindPrevKeyTime((float)_playbackTime, out float t)) return false;
        ScrubTo(t);
        return true;
    }

    public bool GoToNextKey()
    {
        if (!_model.TryFindNextKeyTime((float)_playbackTime, out float t)) return false;
        ScrubTo(t);
        return true;
    }

    public void GoToFirstKey() => ScrubTo(0);
    public void GoToLastKey() => ScrubTo(_model.Clip?.Duration ?? 0);

    public bool AddKeyframeAtPlayhead()
    {
        if (_showCurves || QueryDopesheet) return AddDisplayedCurveKeys((float)_playbackTime);
        if (_model.ClipIsReadOnly) return false;
        SnapshotClip();
        return _model.AddKeyframeAtTime((float)_playbackTime);
    }

    /// <summary>★ M39/M40 — Add an authored clip event at the playhead.</summary>
    public bool RequestAddEvent()
    {
        return AddClipEvent((float)_playbackTime, "NewEvent");
    }

    private void DrawPlaybackControls(Paper paper)
    {
        HandlePlaybackShortcut(paper);

        var previewBtn = paper.Box("animclip_preview").Width(60).Height(20)
            .BackgroundColor(_previewEnabled ? Color.FromArgb(70, 96, 124) : Color.Transparent)
            .Hovered.BackgroundColor(Color.FromArgb(85, 116, 150)).End()
            .Text("Preview", EditorTheme.DefaultFont!).TextColor(AnimationEditorChrome.Text)
            .FontSize(12).Alignment(TextAlignment.MiddleCenter).Tooltip("Enable/disable scene preview mode.");
        if (_model.Clip != null && _model.Root != null && !Application.IsPlaying)
            previewBtn.OnClick(0, (_, _) => IsPreviewEnabled = !_previewEnabled);
        else previewBtn.IsNotInteractable();

        DrawTransportButton(paper, "animclip_rec", AnimationIcons.Record,
            "Enable/disable keyframe recording mode.", () => IsRecording = !_recording, _recording,
            _model.Root != null && !_model.ClipIsReadOnly, 16, AnimationEditorChrome.RecordingHeader, AnimationEditorChrome.RecordingHeader);

        using (paper.Row("animclip_transport").Height(20).Width(120).ColBetween(0).Enter())
        {
            DrawTransportButton(paper, "animclip_firstkey", AnimationIcons.TransportFirst, "Go to the beginning of the animation clip.", GoToFirstKey);
            DrawTransportButton(paper, "animclip_prevkey", AnimationIcons.TransportPrevious, "Go to previous keyframe.", () => GoToPrevKey());
            DrawTransportButton(paper, "animclip_play", AnimationIcons.TransportPlay, "Play the animation clip.", () => IsPreviewPlaying = !_isPlaying, _isPlaying, _model.Root != null);
            DrawTransportButton(paper, "animclip_nextkey", AnimationIcons.TransportNext, "Go to next keyframe.", () => GoToNextKey());
            DrawTransportButton(paper, "animclip_lastkey", AnimationIcons.TransportLast, "Go to the end of the animation clip.", GoToLastKey);
        }
    }

    private void HandlePlaybackShortcut(Paper paper)
    {
        AnimationTransportShortcutRegistration.EnsureRegistered();
        // Unity's dispatcher requires this AnimationWindow to own focus and have an enabled state;
        // text entry, modal search and shortcut rebinding keep their keyboard ownership here.
        if (!ReferenceEquals(DockSpace.FocusedPanel, this)
            || _model.Clip is not { IsDisposed: false }
            || _model.Root is not { IsDisposed: false }
            || Application.IsPlaying
            || _showAddProperty
            || TextFieldOwnsKeyboard(paper)
            || paper.WantsCaptureKeyboard
            || ShortcutManager.IsRebinding
            || ShortcutIntegration.ShouldSuppressEditorShortcuts)
            return;

        ShortcutBinding? binding = ShortcutManager.GetBinding(AnimationTransportShortcutRegistration.PlayId);
        if (binding == null) return;
        if (_playbackShortcutKeyCode != binding.Key)
        {
            _playbackShortcutKeyCode = binding.Key;
            _playbackShortcutKeyMapped = Enum.TryParse(binding.Key.ToString(), out _playbackShortcutPaperKey);
        }

        if (_playbackShortcutKeyMapped && IsPlaybackBindingPressed(paper, binding, _playbackShortcutPaperKey))
            IsPreviewPlaying = !IsPreviewPlaying;
    }

    private static bool IsPlaybackBindingPressed(Paper paper, ShortcutBinding binding, PaperKey key)
    {
        if (!paper.IsKeyPressed(key)) return false;

        bool ctrl = RuntimeUtils.IsMac()
            ? paper.IsKeyDown(PaperKey.LeftSuper) || paper.IsKeyDown(PaperKey.RightSuper)
            : paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        bool alt = paper.IsKeyDown(PaperKey.LeftAlt) || paper.IsKeyDown(PaperKey.RightAlt);
        return binding.Ctrl == ctrl && binding.Shift == shift && binding.Alt == alt;
    }

    private static void DrawTransportButton(Paper paper, string id, IOrigamiIcon art, string tooltip, Action action,
        bool active = false, bool enabled = true, float iconSize = 20, Color? activeColor = null, Color? hoverColor = null)
    {
        enabled &= !Application.IsPlaying;
        var button = paper.Box(id).Width(24).Height(20)
            .BackgroundColor(active ? activeColor ?? Color.FromArgb(70, 96, 124) : Color.Transparent)
            .Hovered.BackgroundColor(hoverColor ?? Color.FromArgb(70, 70, 70)).End()
            .Icon(paper, art, active ? Color.FromArgb(enabled ? 255 : 128, Color.White) : AnimationIcons.ChromeInk(enabled ? 255 : 128), size: iconSize)
            .Tooltip(tooltip);
        if (enabled) button.OnClick(0, (_, _) => action());
        else button.IsNotInteractable();
    }

    private void DrawAuthoringControls(Paper paper)
    {
        using (paper.Row("animclip_authoring").Height(20).Width(48).ColBetween(0).Enter())
        {
            DrawTransportButton(paper, "animclip_addkey", AnimationIcons.AddKey,
                "Add keyframe.", () => AddKeyframeAtPlayhead(),
                enabled: !_model.ClipIsReadOnly && (_model.Clip!.Bones.Count > 0 || _model.Clip.GenericCurves.Count > 0 || _model.Clip.BlendShapes.Count > 0), iconSize: 16);
            DrawTransportButton(paper, "animclip_addevent", AnimationIcons.AddEvent,
                "Add event.", () => RequestAddEvent(), enabled: !_model.ClipIsReadOnly, iconSize: 16);
        }
    }

    private void DrawTimeFields(Paper paper)
    {
        // Foundation PlayControls timeInput is 128px minimum, 18px high and centered.
        // Include binding and format in the ID so an unfinished edit cannot seek a new clip.
        int version = _toolbarBindingVersion;
        var format = TimeFormat;
        int formatRevision = EditorSettings.Instance.AnimationTimeFormatRevision;
        float rate = _model.FrameRate;
        int rateKey = BitConverter.SingleToInt32Bits(rate);
        using (paper.Row("animclip_time_input").Size(128, ToolbarHeight).Padding(0, 0, 2, 2).Enter())
        {
            if (_timeFieldTextTime != _playbackTime || _timeFieldTextRate != rate || _timeFieldTextFormat != format)
            {
                _timeFieldTextTime = _playbackTime; _timeFieldTextRate = rate; _timeFieldTextFormat = format;
                _timeFieldText = AnimationTimeFieldText.Format(format, _playbackTime, PlaybackFrame, rate);
            }
            Origami.TextField(paper, $"animclip_time_{version}_{format}_{formatRevision}_{rateKey}", _timeFieldText, value =>
            {
                if (version != _toolbarBindingVersion || formatRevision != EditorSettings.Instance.AnimationTimeFormatRevision
                    || format != TimeFormat || rate != _model.FrameRate
                    || _model.Clip is not { IsDisposed: false } || _model.Root is { IsDisposed: true }
                    || !AnimationTimeFieldText.TryGetFrame(format, value, rate, out int frame)) return;
                PlaybackFrame = frame;
            }).Toolbar(18, 12).Width(128).Mono().MaxLength(128).Delayed().Show();
        }
    }
}

internal static class AnimationTransportShortcutRegistration
{
    internal const string PlayId = "Animation/PlayAnimation";
    private static bool _registered;

    [InitializeOnLoad]
    public static void Register() => EnsureRegistered();

    internal static void EnsureRegistered()
    {
        if (_registered) return;
        ShortcutManager.LoadOverrides();
        // Default Animation view transport shortcut: Space toggles playback.
        ShortcutManager.Register(PlayId, "Play Animation", KeyCode.Space);
        _registered = true;
    }
}
