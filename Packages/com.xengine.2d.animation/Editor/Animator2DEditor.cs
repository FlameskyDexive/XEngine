// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;
using XEngine.Vector.Spatial;

namespace XEngine.Editor.TwoD.Animation;

// The editor registry shares one inspector instance between objects. Keep playheads independent.
[CustomEditor(typeof(Animator2D))]
public sealed class Animator2DEditor : CustomEditor
{
    private readonly ConditionalWeakTable<Animator2D, Animator2DPreview> _previews = new();

    public override void OnGUI(Paper paper, string id, object target)
    {
        var actor = (Animator2D)target;
        if (!Application.IsPlaying)
            _previews.GetValue(actor, static a => new Animator2DPreview(a)).Draw(paper, id);
        else
            Origami.Label(paper, id + "_live", actor.FrameCount == 0
                ? $"{actor.Animation}   {actor.Position:F2} s" : $"{actor.Animation}   {actor.Frame + 1} / {actor.FrameCount}").Show();
        DrawDefaultInspector(paper, id, target);
    }
}

internal sealed class Animator2DPreview
{
    private readonly Animator2D _actor;
    private SpriteRenderer? _renderer;
    private SpritePlayback2D _clock;
    private readonly List<string> _names = [];
    private readonly List<AnimationClip> _clips = [];
    private long _last, _lastDraw = -1;
    private AnimationClip? _fitted;
    private Float2 _extent, _anchor;
    private long _retryFit;
    private AssetRef<AnimationClip>[]? _bound;
    private bool _active;
    private int _index;
    private string _error = "";
    private readonly Action<Canvas, Rect> _draw;
    private readonly Action<int> _choose, _seek;
    private readonly Action _toggle, _stop, _previous, _next, _setDefault, _edit;
    private static string Ui(string zh, string en) =>
        EditorSettings.Instance.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;

    internal Animator2DPreview(Animator2D actor)
    {
        _actor = actor;
        _draw = DrawSprite;
        _choose = Choose;
        _seek = Seek;
        _toggle = Toggle;
        _stop = Stop;
        _previous = () => Seek(_clock.Frame - 1);
        _next = () => Seek(_clock.Frame + 1);
        _setDefault = SetDefault;
        _edit = Edit;
    }

    internal bool Playing { get; private set; }
    internal int Frame => _clock.Frame;

    internal void Refresh()
    {
        _renderer = _actor.GetComponent<SpriteRenderer>();
        _names.Clear();
        _clips.Clear();
        int selected = -1, initial = 0;
        var refs = _actor.Clips;
        // Resolve the clip metadata on first inspection so streamed sub-assets cannot
        // reorder the dropdown underneath a click. Leave textures on the async path.
        bool changed = !ReferenceEquals(_bound, refs);
        _bound = refs;
        for (int i = 0; refs != null && i < refs.Length; i++)
        {
            if (changed && refs[i].ResWeak is null) refs[i].EnsureLoaded();
            if (refs[i].Res is not { IsDisposed: false } clip) continue;
            int index = _clips.Count;
            if (clip.Name.Equals(_actor.DefaultAnimation, StringComparison.OrdinalIgnoreCase)) initial = index;
            if (ReferenceEquals(clip, _clock.Clip)) selected = index;
            _names.Add(clip.Name);
            _clips.Add(clip);
        }
        if (selected >= 0 && _clock.Clip is not null) { _index = selected; return; }
        if (_active) Stop();
        _clock = default;
        _index = initial;
        if (_clips.Count > 0) _clock.Select(_clips[initial]);
    }

    internal void Choose(int index)
    {
        if ((uint)index >= (uint)_clips.Count) return;
        _index = index;
        _clock = default;
        if (!_clock.Select(_clips[index])) { Stop(); return; }
        _last = Stopwatch.GetTimestamp();
        _active = true;
        Submit();
    }

    internal void Toggle()
    {
        if (_clock.FrameCount == 0) return;
        if (_clock.Finished) _clock.SeekFrame(0);
        Playing = !Playing;
        _last = Stopwatch.GetTimestamp();
        _active = true;
        Submit();
    }

    internal void Stop()
    {
        Playing = _active = false;
        _clock.SeekFrame(0);
        _renderer?.ClearSpritePreview();
    }

    internal void Seek(int frame)
    {
        Playing = false;
        _clock.SeekFrame(frame);
        var sprite = _clock.Sprite;
        sprite.EnsureLoaded();
        _active = true;
        Submit();
    }

    internal void Tick(float dt)
    {
        if (Playing)
        {
            _clock.Advance(dt * _actor.SpeedScale);
            if (_clock.Finished) Playing = false;
        }
        Submit();
    }

    private void Submit()
    {
        if (_active && _clock.FrameCount > 0 && _renderer is { IsDisposed: false })
            _renderer.PreviewSprite(_clock.Sprite);
    }

    internal void SetDefault()
    {
        if (_clock.Clip is not { IsDisposed: false } clip || _renderer is null) return;
        Undo.RegisterFullObjectHierarchyUndo(_actor.GameObject, "Set Default Animation");
        _actor.DefaultAnimation = clip.Name;
        var first = _clock;
        first.SeekFrame(0);
        if (first.FrameCount > 0) _renderer.Sprite = first.Sprite;
        EditorSceneManager.MarkSceneDirty(_actor.GameObject.Scene);
    }

    private bool EditSkeleton => _clock.Clip?.Bones.Count > 0 ||
        (_clock.Clip is null && _actor.GetComponent<SpriteSkin>() is not null);

    private void Edit()
    {
        _error = "";
        Stop();
        if (EditSkeleton)
        {
            var app = EditorApplication.Instance;
            app?.OpenPanel(typeof(AnimationClipWindow));
            if (app?.FindOpenPanel(typeof(AnimationClipWindow)) is AnimationClipWindow window)
                window.Bind(_actor.GameObject, _clock.Clip);
            return;
        }
        SpriteAnimationWindow.Open();
        if (_clips.Count == 0) return;
        try
        {
            if (EditorApplication.Instance?.FindOpenPanel(typeof(SpriteAnimationWindow)) is SpriteAnimationWindow panel)
                panel.OpenActor(_actor.GameObject);
        }
        catch (InvalidOperationException ex) { _error = ex.Message; }
    }

    // Dropping a whole Aseprite document appends its actions without erasing existing ones.
    internal void Append(Guid[] assets)
    {
        _error = "";
        if (EditorAssetBackend.Instance is not { } db) return;
        var ids = new List<Guid>();
        foreach (var item in _actor.Clips ?? [])
            if (item.AssetID != Guid.Empty && !ids.Contains(item.AssetID)) ids.Add(item.AssetID);
        int first = ids.Count;
        foreach (var id in assets)
        {
            if (db.Get(id) is AsepriteAsset sheet)
            {
                foreach (var item in sheet.AnimationClips)
                    if (!ids.Contains(item.AssetID)) ids.Add(item.AssetID);
            }
            else if (db.Get(id) is AnimationClip && !ids.Contains(id)) ids.Add(id);
        }
        if (first == ids.Count) { _error = Ui("没有新片段。", "No new clips."); return; }
        SpriteAnimationWindow.BindActor(_actor.GameObject, ids, _actor.Mode);
        Refresh();
        Choose(first);
    }

    internal void Draw(Paper paper, string id)
    {
        if (_lastDraw >= 0 && Time.FrameCount > _lastDraw + 1) Stop();
        _lastDraw = Time.FrameCount;
        Refresh();
        if (_clips.Count > 0)
            Origami.Dropdown(paper, id + "_choice", _index, _choose, _names).Show();
        if (Playing)
        {
            long now = Stopwatch.GetTimestamp();
            Tick((float)Stopwatch.GetElapsedTime(_last, now).TotalSeconds);
            _last = now;
            EditorApplication.Instance?.RequestContinuousRedraw();
        }
        else Submit();

        using (paper.Box(id + "_canvas").Height(126).Clip().Rounded(4).BackgroundColor(EditorTheme.Toolbar).Enter())
        {
            paper.Draw(_draw);
            if (paper.IsParentHovered && DragDrop.Payload is AssetDragPayload payload)
            {
                if (DragDrop.IsDragging) DragDrop.SetVisualMode(paper, DragVisualMode.Link);
                if (DragDrop.IsDropFrameFor(paper))
                {
                    DragDrop.EndDrag();
                    try { Append(payload.AssetGuids); }
                    catch (Exception e) { _error = e.Message; }
                }
            }
        }
        if (_clock.FrameCount > 0)
        {
            using (paper.Row(id + "_transport").Height(26).RowBetween(4).Enter())
            {
                Origami.Button(paper, id + "_prev", "◀", _previous).Width(30).Show();
                Origami.Button(paper, id + "_play", Playing ? Ui("暂停", "Pause") : Ui("播放", "Play"), _toggle).Width(56).Show();
                Origami.Button(paper, id + "_stop", Ui("停止", "Stop"), _stop).Width(50).Show();
                Origami.Button(paper, id + "_next", "▶", _next).Width(30).Show();
                Origami.Label(paper, id + "_frame", $"{Frame + 1} / {_clock.FrameCount}").Show();
            }
            if (_clock.FrameCount > 1)
                Origami.IntSlider(paper, id + "_seek", Frame, _seek, 0, _clock.FrameCount - 1).Show();
        }
        using (paper.Row(id + "_tools").Height(26).RowBetween(4).Enter())
        {
            if (_clock.Clip is { } clip)
            {
                if (_actor.DefaultAnimation != clip.Name)
                    Origami.Button(paper, id + "_default", Ui("设为默认", "Set Default"), _setDefault).Width(100).Show();
                else Origami.Label(paper, id + "_default", Ui("默认动作", "Default")).Width(100).Show();
            }
            Origami.Button(paper, id + "_edit", EditSkeleton ? Ui("编辑骨骼", "Edit Bones") : Ui("编辑序列帧", "Edit Frames"), _edit).Width(108).Show();
        }
        if (_error.Length > 0) Origami.Label(paper, id + "_error", _error).Show();
    }

    private void DrawSprite(Canvas canvas, Rect rect)
    {
        if (_clock.FrameCount == 0)
        {
            string hint = _clips.Count == 0 ? Ui("拖入动画片段或 Aseprite", "Drop clips or Aseprite") :
                _clock.Clip?.Bones.Count > 0 ? Ui("在动画窗口预览或录制骨骼", "Preview or record bones in Animation") :
                Ui("没有可预览的精灵帧", "No sprite frames");
            canvas.DrawText(hint, rect.Min.X + 10, rect.Min.Y + 52, new Color32(184, 190, 200, 255), 13, EditorTheme.DefaultFont!);
            return;
        }
        if (_clock.Sprite.Res is not { } sprite || sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0) return;
        if (sprite.PixelsPerUnit <= 0 || _clock.Clip is not { IsDisposed: false } clip) return;
        if (!ReferenceEquals(_fitted, clip) || (_retryFit != 0 && Environment.TickCount64 >= _retryFit))
        {
            // A common scale and pivot keep trimmed frames from wobbling in the inspector.
            _fitted = clip;
            _retryFit = 0;
            float left = 0, right = 0, top = 0, bottom = 0;
            var keys = AnimationEditor.SpriteAnimationUtility.GetRootTrack(clip)!.Keys;
            for (int i = 0; i < keys.Count; i++)
            {
                var frame = keys[i].Sprite;
                if (frame.Res is not { } image)
                {
                    if (!frame.IsExplicitNull) _retryFit = Environment.TickCount64 + 250;
                    continue;
                }
                if (image.PixelsPerUnit <= 0) continue;
                var size = image.SizeInUnits;
                left = Math.Max(left, size.X * image.Pivot.X);
                right = Math.Max(right, size.X * (1 - image.Pivot.X));
                top = Math.Max(top, size.Y * (1 - image.Pivot.Y));
                bottom = Math.Max(bottom, size.Y * image.Pivot.Y);
            }
            _anchor = new(left, top);
            _extent = new(left + right, top + bottom);
        }
        if (_extent.X <= 0 || _extent.Y <= 0) return;
        float zoom = Math.Min((rect.Size.X - 12) / _extent.X, (rect.Size.Y - 12) / _extent.Y);
        if (zoom <= 0) return;
        var pivot = rect.Min + (rect.Size - _extent * zoom) * .5f + _anchor * zoom;
        float scale = zoom / sprite.PixelsPerUnit;
        SpriteAnimationWindow.Image(canvas, sprite, pivot.X - sprite.Rect.Width * sprite.Pivot.X * scale,
            pivot.Y - sprite.Rect.Height * (1 - sprite.Pivot.Y) * scale, scale, new Color32(255, 255, 255, 255));
    }
}
