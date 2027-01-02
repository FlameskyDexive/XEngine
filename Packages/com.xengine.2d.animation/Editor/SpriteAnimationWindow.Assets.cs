// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Importers;
using XEngine.Editor.Inspector;
using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.TwoD.Animation;

using Sprite = global::XEngine.Runtime.Resources.Sprite;

public sealed partial class SpriteAnimationWindow
{
    private SpriteEditTarget? _slicing;

    private static T? Load<T>(Guid id) where T : EngineObject
    {
        var asset = new AssetRef<T>(id);
        asset.EnsureLoaded();
        return asset.ResWeak;
    }

    private static Type? AssetType(EditorAssetBackend db, Guid id)
    {
        if (db.TryGetParentGuid(id, out var parent))
            foreach (var sub in db.GetSubAssets(parent))
                if (sub.Guid == id) return sub.Type;
        return db.GetEntry(id)?.MainAssetType;
    }

    private void AddSelection()
    {
        if (Selection.ActiveObject is GameObject actor)
        {
            OpenActor(actor);
            return;
        }
        var ids = new List<Guid>();
        foreach (object item in Selection.Selected)
        {
            if (item is ContentItem { IsFolder: false } entry) ids.Add(entry.Guid);
            else if (item is EngineObject asset && asset.AssetID != Guid.Empty) ids.Add(asset.AssetID);
        }
        ImportAssets(ids, Input.IsShiftPressed);
    }

    private void Browse(Type type)
    {
        SelectorModal.Open(Ui("选择资源", "Choose asset"), type, SelectorTabs.Assets, asset =>
        {
            if (asset is EngineObject { IsDisposed: false } value && value.AssetID != Guid.Empty)
                ExecuteImport([value.AssetID]);
        });
    }

    private void ExecuteImport(IReadOnlyList<Guid> ids)
    {
        try { ImportAssets(ids, Input.IsShiftPressed); }
        catch (Exception e) { _hint = e.Message; }
    }

    /// <summary>Add project sprites in selection order or open the selected sheet, clips or Aseprite animations.</summary>
    public void AddAssets(IReadOnlyList<Guid> ids)
        => ImportAssets(ids, false);

    private void ImportAssets(IReadOnlyList<Guid> ids, bool insertBefore, bool showSheet = false)
    {
        if (Application.IsPlaying || EditorAssetBackend.Instance is not { } db) return;
        _slicing = null;
        _playing = false;
        var clips = new List<SpriteSequence>();
        var sprites = new List<AssetRef<Sprite>>();
        _hint = "";
        for (int i = 0; i < ids.Count; i++)
        {
            Guid id = ids[i];
            if (id == Guid.Empty) continue;
            var type = AssetType(db, id);
            if (type == typeof(Sprite)) sprites.Add(new(id));
            else if (type == typeof(AnimationClip)) ReadClip(id);
            else if (type == typeof(AsepriteAsset) && Load<AsepriteAsset>(id) is { } document)
            {
                foreach (var clip in document.AnimationClips) ReadClip(clip.AssetID);
            }
            else if (type == typeof(AsepriteTagAsset) && Load<AsepriteTagAsset>(id) is { } tag) ReadClip(tag.Clip.AssetID);
            else if (type == typeof(Texture2D))
            {
                var slices = new List<Sprite>();
                foreach (var sub in db.GetSubAssets(id))
                    if (sub.Type == typeof(Sprite) && Load<Sprite>(sub.Guid) is { } sprite) slices.Add(sprite);
                if (slices.Count == 0 && ids.Count == 1)
                {
                    if (!showSheet) PrepareSheet(id);
                    return;
                }
                // Sprite rects use a bottom-left origin. Follow the sheet's visual reading order.
                slices.Sort(static (a, b) => a.Rect.MaxY != b.Rect.MaxY
                    ? b.Rect.MaxY.CompareTo(a.Rect.MaxY) : a.Rect.X.CompareTo(b.Rect.X));
                if (ids.Count == 1 && (showSheet || slices.Count > 1))
                {
                    CloseSheet();
                    _sheet = new(id);
                    _sliceRects = new SpriteRect[slices.Count];
                    for (int n = 0; n < slices.Count; n++)
                    {
                        _slices.Add(new(slices[n]));
                        _sliceRects[n] = slices[n].Rect;
                    }
                    _hint = Ui("单击或拖框选帧，Shift 插入。滚轮缩放，空格拖动平移。",
                        "Click or box-select. Shift to insert. Scroll to zoom, Space + drag to pan.");
                    return;
                }
                foreach (var sprite in slices) sprites.Add(new(sprite));
            }
        }
        if (clips.Count != 0)
        {
            _session.Open(clips);
            CloseSheet();
        }
        if (sprites.Count != 0) _session.Append(sprites, insertBefore);
        if (clips.Count == 0 && sprites.Count == 0)
            _hint = Ui("请选择 Sprite、纹理、动画片段、角色或 Aseprite 文件。", "Choose sprites, a sheet, clips, an actor or an Aseprite file.");
        RevealSelection();

        void ReadClip(Guid guid)
        {
            if (guid != Guid.Empty && Load<AnimationClip>(guid) is { } clip &&
                SpriteSequence.FromClip(clip) is { } sequence) clips.Add(sequence);
        }
    }

    private void FinishSlicing()
    {
        if (_slicing is not { Dirty: false } target) return;
        _slicing = null;
        _hint = "";
        if (target.Settings.Mode == SpriteMode.None || target.Settings.Slices.Count == 0) return;
        try { ImportAssets([target.TextureGuid], false, showSheet: true); }
        catch (Exception error) { _hint = error.Message; }
    }

    // The Sprite Editor's slicer does not switch a regular PNG from None to Multiple.
    // Prepare a shared draft only. Apply, revert and import conflict checks stay in Sprite Editor.
    private void PrepareSheet(Guid id)
    {
        var target = SpriteEditRegistry.Get(id);
        if (target.Dirty || target.Settings.Slices.Count != 0 || target.Settings.Mode != SpriteMode.None)
        {
            _hint = Ui("先在 Sprite Editor 确认切片并应用。", "Review and Apply your slices in Sprite Editor.");
            if (target.Dirty) _slicing = target;
            SpriteEditorWindow.OpenFor(id);
            return;
        }
        if (Load<Texture2D>(id) is not { } texture) return;
        int width = (int)texture.Width, height = (int)texture.Height;
        int columns = width % 4 == 0 ? 4 : 1, rows = 1;
        string error = "";
        var dialog = new DialogModal
        {
            Title = Ui("精灵切片  ", "Slice Sheet  ") + texture.Name,
            Width = 465,
            DrawContent = paper =>
            {
                Origami.Label(paper, "sa_slice_help", Ui("生成 Multiple 草稿，请在 Sprite Editor 预览并点击 Apply。",
                    "Preview a Multiple draft in Sprite Editor. Use Apply to save it.")).Show();
                using (paper.Row("sa_slice_size").Height(30).RowBetween(5).Enter())
                {
                    Caption(paper, "sa_columns", Ui("列", "Columns"), 66);
                    Origami.NumericField<int>(paper, "sa_cols", columns, v => columns = v).Width(80).Show();
                    Caption(paper, "sa_rows", Ui("行", "Rows"), 46);
                    Origami.NumericField<int>(paper, "sa_lines", rows, v => rows = v).Width(80).Show();
                }
                Origami.Label(paper, "sa_slice_status", error).Show();
            }
        };
        dialog.Button(Ui("取消", "Cancel"), () => Modal.Remove(dialog));
        dialog.Button(Ui("预览切片", "Preview slices"), () =>
        {
            if (Application.IsPlaying || texture.IsDisposed || target.Dirty || target.Settings.Slices.Count != 0 ||
                target.Settings.Mode != SpriteMode.None || !ReferenceEquals(SpriteEditRegistry.Get(id), target))
            {
                Modal.Remove(dialog);
                _hint = Ui("纹理状态已变化，请重新选择。", "Texture state changed. Select the sheet again.");
                return;
            }
            if (columns < 1 || rows < 1 || (long)columns * rows > 65536 || width % columns != 0 || height % rows != 0)
            {
                error = Ui("行列须平分纹理且总数不超过 65536。", "Use an even grid of up to 65,536 cells.") + $"  {width} × {height}";
                return;
            }
            PreviewGrid(target, texture, columns, rows);
            Modal.Remove(dialog);
            _hint = Ui("在 Sprite Editor 点击 Apply，将自动显示图集。", "Click Apply in Sprite Editor to open the sheet here.");
            SpriteEditorWindow.OpenFor(id);
        }, OrigamiVariant.Primary);
        ShowDialog(dialog);
    }

    private void PreviewGrid(SpriteEditTarget target, Texture2D texture, int columns, int rows)
    {
        var settings = target.Settings;
        settings.Mode = SpriteMode.Multiple;
        settings.SlicingTool = SpriteSlicingTool.GridByCount;
        settings.GridCellCount = new(columns, rows);
        settings.GridPadding = settings.GridOffset = default;
        settings.KeepEmptyRects = true;
        settings.Slices = SpriteSlicer.Slice(settings, (int)texture.Width, (int)texture.Height, null, texture.Name);
        target.Dirty = true;
        _slicing = target;
    }

    private static SpriteAnimationDuration CheckDuration(SpriteSequence sequence)
    {
        if (!sequence.Dirty || sequence.Frames.Length == 0 || sequence.Destination.Asset == Guid.Empty) return default;
        if (Load<AnimationClip>(sequence.Destination.Asset) is not { } clip)
            throw new InvalidOperationException(Ui("无法加载原片段  ", "Cannot load the source clip  ") + sequence.Name);
        return SpriteAnimationUtility.AnalyzeDuration(clip, sequence.Frames);
    }

    // Check the entire batch before writing even the first .anim. Cancel leaves every draft untouched.
    private DialogModal? DurationDialog(Command command)
    {
        bool all = command is Command.SaveAll or Command.Bind;
        if (!all && command is not (Command.Save or Command.SaveCopy or Command.Events)) return null;
        var clips = _session.Clips;
        int selected = _session.Clip;
        var actor = _actor;
        int count = 0, events = 0, tracks = 0;
        string first = "";
        for (int i = all ? 0 : selected; i < (all ? clips.Length : selected + 1); i++)
        {
            var timing = CheckDuration(clips[i]);
            if (!timing.PreservesDuration) continue;
            if (count++ == 0) first = $"{clips[i].Name}   {timing.Saved:0.###} s  →  {timing.Requested:0.###} s";
            events += timing.Events;
            tracks += timing.Tracks;
        }
        if (count == 0) return null;
        var dialog = new DialogModal
        {
            Title = Ui("缩短动画会截断其他内容", "Shortening would cut off animation data"),
            Width = 515,
            DrawContent = paper =>
            {
                Origami.Label(paper, "sa_duration_clip", first).Show();
                Origami.Label(paper, "sa_duration_loss", Ui(
                    $"受影响的片段 {count} 个，事件 {events} 个，其他轨道 {tracks} 条。",
                    $"Affected clips  {count}      Events  {events}      Other tracks  {tracks}")).Show();
                Origami.Label(paper, "sa_duration_hold", Ui("保持原时长会让最后一帧持续到原片段结尾。",
                    "Keep the original duration to hold the last sprite until the original end.")).Show();
            }
        };
        dialog.Button(Ui("取消", "Cancel"), () => Modal.Remove(dialog));
        dialog.Button(Ui("保留原时长并保存", "Keep Duration & Save"), () =>
        {
            Modal.Remove(dialog);
            if (!ReferenceEquals(clips, _session.Clips) || selected != _session.Clip ||
                (command == Command.Bind && !ReferenceEquals(actor, _actor)))
            {
                _hint = Ui("选择已变更，请重新保存。", "Selection changed. Save again to confirm.");
                return;
            }
            Execute(command, confirmedDuration: true);
        }, OrigamiVariant.Primary);
        return dialog;
    }

    private Guid SaveClip(SpriteSequence sequence, string folder, bool forceCopy = false)
    {
        var output = sequence.Destination;
        if (!forceCopy && !sequence.Dirty && output.Asset != Guid.Empty) return output.Asset;
        var timing = CheckDuration(sequence);
        Guid id = SpriteAnimationUtility.SaveClip(sequence.Name.Trim(), sequence.Frames, sequence.Fps, sequence.Loop,
            output.Asset, folder, forceCopy);
        _session.AcceptSave(sequence, id, timing);
        return id;
    }

    private void SaveCurrent(bool copy)
    {
        var sequence = _session.Current;
        Guid id = SaveClip(sequence, AssetCreateMenu.GetCurrentFolder(), copy || !SpriteAnimationUtility.IsEditable(sequence.Destination.Asset));
        Saved(id);
    }

    private void OpenEvents()
    {
        SaveCurrent(false);
        Guid id = _session.Current.Destination.Asset;
        if (EditorAssetBackend.Instance?.GuidToPath(id) is not string path || Load<AnimationClip>(id) is not { } clip)
            throw new InvalidOperationException(Ui("无法打开动画片段。", "Could not open this animation clip."));
        // The standard Animation window follows selection on its first frame.
        Selection.Select(new ContentItem { Name = clip.Name, RelativePath = path, Guid = id });
        var app = EditorApplication.Instance;
        app?.OpenPanel(typeof(AnimationClipWindow));
        if (app?.FindOpenPanel(typeof(AnimationClipWindow)) is AnimationClipWindow editor)
            editor.Bind(_actor, clip);
    }

    private void Saved(Guid id)
    {
        _hint = Ui("已保存  ", "Saved  ") + EditorAssetBackend.Instance?.GuidToPathIncludingSubAssets(id);
        Selection.Ping(id);
    }

    /// <summary>Open the selected actor's sprite clips in playback order and restore its movement preset.</summary>
    public void OpenActor(GameObject target)
    {
        if (Application.IsPlaying) throw new InvalidOperationException(Ui("请先停止运行。", "Exit Play mode first."));
        if (target is not { IsDisposed: false, Scene: not null } ||
            target.GetComponent<Animator2D>() is not { Clips: { Length: > 0 } } driver)
            throw new InvalidOperationException(Ui("请选择已有动画片段的角色。", "Select an actor with clips on Animator2D."));

        var clips = new SpriteSequence[driver.Clips.Length];
        for (int i = 0; i < clips.Length; i++)
        {
            var id = driver.Clips[i].AssetID;
            if (id == Guid.Empty || Load<AnimationClip>(id) is not { } clip || SpriteSequence.FromClip(clip) is not { } sequence)
                throw new InvalidOperationException(Ui("无法读取角色的精灵动画片段 #", "Cannot read actor sprite clip #") + (i + 1));
            clips[i] = sequence;
        }
        if (!_session.OpenActor(clips))
            throw new InvalidOperationException(Ui("请先保存或关闭不属于该角色的草稿。", "Save or close unrelated drafts before loading this actor."));
        _actor = target;
        _mode = driver.Mode;
        _playing = false;
        _slicing = null;
        CloseSheet();
        _hint = Ui("已读取角色  ", "Opened clips from  ") + target.Name;
        RevealSelection();
    }

    /// <summary>Save nonempty drafts, retaining unedited source references. Optionally bind the ordered clips to a scene actor.</summary>
    public Guid[] SaveClips(GameObject? target = null)
    {
        if (Application.IsPlaying) throw new InvalidOperationException(Ui("请先停止运行。", "Exit Play mode first."));
        if (target is { IsDisposed: true } or { Scene: null })
            throw new InvalidOperationException(Ui("请选择场景中的角色。", "Select an actor in the scene."));
        var names = target is null ? null : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (var clip in _session.Clips)
        {
            if (clip.Frames.Length == 0) continue;
            count++;
            if (string.IsNullOrWhiteSpace(clip.Name))
                throw new InvalidOperationException(Ui("请为每个动画命名。", "Give each clip a name."));
            if (names != null && !names.Add(clip.Name.Trim()))
                throw new InvalidOperationException(Ui("请先修改重名动画（不区分大小写）  ", "Rename duplicate clips before binding  ") + clip.Name);
        }
        if (count == 0) throw new InvalidOperationException(Ui("请先添加帧。", "Add some frames first."));

        string folder = AssetCreateMenu.GetCurrentFolder();
        var ids = new Guid[count];
        int index = 0;
        foreach (var clip in _session.Clips)
            if (clip.Frames.Length > 0) ids[index++] = SaveClip(clip, folder);
        if (target is not null)
        {
            BindActor(target, ids, _mode);
            _actor = target;
            _hint = Ui("动画已绑定至  ", "Bound clips to  ") + target.Name;
        }
        else _hint = Ui("已保存动画片段  ", "Saved clips  ") + count;
        return ids;
    }

    internal static void BindActor(GameObject target, IReadOnlyList<Guid> ids, Animator2DMode mode)
    {
        var references = new AssetRef<AnimationClip>[ids.Count];
        for (int i = 0; i < ids.Count; i++) references[i] = new(ids[i]);
        SpriteAnimationUtility.Bind(target, ids, (actor, initial) =>
        {
            var player = actor.GetComponent<Animator2D>() ?? actor.AddComponent<Animator2D>();
            player.Clips = references;
            player.DefaultAnimation = initial.Name;
            player.Mode = mode;
            player.Rebind();
        }, target.GetComponent<Animator2D>()?.DefaultAnimation);
    }
}
