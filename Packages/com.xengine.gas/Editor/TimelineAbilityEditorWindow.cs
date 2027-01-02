// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Scribe;
using XEngine.Vector;
using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.GAS.Editor;

/// <summary>
/// Frame-accurate visual track editor for <see cref="TimelineAbilityAsset"/> built on XEngine's
/// native OrigamiUI + Quill canvas. Supports scrubbing, Mark diamonds, Clip move/trim handles,
/// adding all 6 GAS track types, Undo snapshots, and live PropertyGrid inspection.
/// </summary>
public sealed class TimelineAbilityEditorWindow : DockPanel, IScriptReloadCleanup
{
    private enum DragKind : byte { None, Scrub, MoveItem, TrimEnd }

    private const float TrackHeaderWidth = 244f;
    private const float ToolbarHeight = 30f;
    private const float RulerHeight = 24f;
    private const float RowHeight = 28f;
    private const float InspectorWidth = 310f;

    private TimelineAbilityAsset? _asset;
    private int _playheadFrame;
    private bool _isPlaying;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private double _playAccum;

    private int _selectedTrack = -1;
    private int _selectedItem = -1;

    private DragKind _dragKind;
    private int _dragStartFrame;
    private int _dragOrigStart;
    private int _dragOrigEnd;
    private bool _undoArmed;
    private bool _previewAttack;

    public override string Title => "GAS Timeline Ability";

    [MenuItem("Window/GAS/Timeline Ability Editor", priority: 32)]
    private static void Open() => GasEditorUtil.OpenTimelineEditor();

    public void SetAsset(TimelineAbilityAsset? asset)
    {
        _asset = asset;
        _playheadFrame = 0;
        _isPlaying = false;
        _selectedTrack = -1;
        _selectedItem = -1;
    }

    public void OnScriptReloadCleanup()
    {
        _asset = null;
        _isPlaying = false;
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        TryAutoLoadSelectedAsset();
        StepPreviewPlayback();

        using (paper.Column("gastl_root").Size(width, height).Enter())
        {
            DrawToolbar(paper, width);

            if (_asset is null || _asset.IsDisposed)
            {
                paper.Box("gastl_empty").Width(width).Height(MathF.Max(40f, height - ToolbarHeight))
                    .BackgroundColor(AnimationEditorChrome.Canvas)
                    .Text("Select or double-click a TimelineAbilityAsset to edit its skill frames.", EditorTheme.DefaultFont!)
                    .TextColor(AnimationEditorChrome.TextMuted)
                    .Alignment(TextAlignment.MiddleCenter);
                return;
            }

            float bodyH = MathF.Max(120f, height - ToolbarHeight);
            float inspW = Math.Clamp(InspectorWidth, 240f, MathF.Max(240f, width * 0.34f));
            float timelineTotalW = MathF.Max(220f, width - inspW);
            float sheetW = MathF.Max(120f, timelineTotalW - TrackHeaderWidth);

            using (paper.Row("gastl_body").Width(width).Height(bodyH).Enter())
            {
                DrawTrackHeaders(paper, _asset, bodyH);
                DrawFrameCanvas(paper, _asset, sheetW, bodyH);
                DrawSelectionInspector(paper, _asset, inspW, bodyH);
            }
        }
    }

    private void TryAutoLoadSelectedAsset()
    {
        if (Selection.ActiveObject is TimelineAbilityAsset selected && !selected.IsDisposed && !ReferenceEquals(selected, _asset))
        {
            SetAsset(selected);
            return;
        }

        if (_asset is null || _asset.IsDisposed)
        {
            TimelineAbilityAsset? first = GasEditorUtil.FindFirstAsset<TimelineAbilityAsset>();
            if (first is not null && !first.IsDisposed)
                SetAsset(first);
        }
    }

    private void StepPreviewPlayback()
    {
        if (!_isPlaying || _asset is null || _asset.IsDisposed)
            return;

        DateTime now = DateTime.UtcNow;
        double dt = (now - _lastTickUtc).TotalSeconds;
        _lastTickUtc = now;
        if (dt <= 0d || dt > 0.25d)
            return;

        double frameDur = 1.0 / Math.Max(1, _asset.FrameRate);
        _playAccum += dt;
        while (_playAccum >= frameDur)
        {
            _playAccum -= frameDur;
            _playheadFrame++;
            if (_playheadFrame >= _asset.TotalFrames)
                _playheadFrame = 0;
        }
    }

    private void DrawToolbar(Paper paper, float width)
    {
        using (paper.Row("gastl_tb").Width(width).Height(ToolbarHeight)
            .BackgroundColor(AnimationEditorChrome.Panel).Padding(6, 6, 3, 3).RowBetween(5).Enter())
        {
            string title = _asset is { IsDisposed: false } ? _asset.UniqueName : "(no TimelineAbility)";
            Origami.Label(paper, "gastl_title", title).Show();

            if (_asset is { IsDisposed: false })
            {
                Origami.Button(paper, "gastl_prev", "<", () =>
                {
                    _isPlaying = false;
                    _playheadFrame = Math.Max(0, _playheadFrame - 1);
                }).Show();
                Origami.Button(paper, "gastl_play", _isPlaying ? "Pause" : "Play", () =>
                {
                    _isPlaying = !_isPlaying;
                    _lastTickUtc = DateTime.UtcNow;
                }).Show();
                Origami.Button(paper, "gastl_next", ">", () =>
                {
                    _isPlaying = false;
                    _playheadFrame = Math.Min(_asset.TotalFrames - 1, _playheadFrame + 1);
                }).Show();

                float sec = _asset.FrameRate > 0 ? (float)_playheadFrame / _asset.FrameRate : 0f;
                Origami.Label(paper, "gastl_frame", $"F {_playheadFrame}/{_asset.TotalFrames} ({sec:F2}s @ {_asset.FrameRate}fps)").Show();

                Origami.Button(paper, "gastl_add_ge", "+Effect", () => AddTrack(_asset, new ReleaseEffectTrack())).Show();
                Origami.Button(paper, "gastl_add_buff", "+Buff", () => AddTrack(_asset, new SelfBuffTrack())).Show();
                Origami.Button(paper, "gastl_add_icue", "+Cue", () => AddTrack(_asset, new InstantCueTrack())).Show();
                Origami.Button(paper, "gastl_add_dcue", "+DurCue", () => AddTrack(_asset, new DurationalCueTrack())).Show();
                Origami.Button(paper, "gastl_add_itask", "+Task", () => AddTrack(_asset, new InstantTaskTrack())).Show();
                Origami.Button(paper, "gastl_add_otask", "+ClipTask", () => AddTrack(_asset, new OngoingTaskTrack())).Show();

                Origami.Button(paper, "gastl_save", "Save", () =>
                {
                    _asset.OnValidate();
                    GasEditorUtil.SaveAsset(_asset);
                    Toasts.Success("GAS", $"Saved {_asset.UniqueName}");
                }).Show();
            }
        }
    }

    private void DrawTrackHeaders(Paper paper, TimelineAbilityAsset asset, float height)
    {
        using (paper.Column("gastl_heads").Width(TrackHeaderWidth).Height(height).Clip()
            .BackgroundColor(AnimationEditorChrome.Panel).Enter())
        {
            paper.Box("gastl_head_r").Width(TrackHeaderWidth).Height(RulerHeight)
                .BackgroundColor(AnimationEditorChrome.Raised)
                .Text("Skill Tracks", EditorTheme.DefaultFont!)
                .TextColor(AnimationEditorChrome.TextMuted)
                .Alignment(TextAlignment.MiddleLeft);

            for (int i = 0; i < asset.Tracks.Count; i++)
            {
                TimelineAbilityTrack track = asset.Tracks[i];
                int idx = i;
                bool sel = idx == _selectedTrack;
                using (paper.Row($"gastl_th{i}").Width(TrackHeaderWidth).Height(RowHeight)
                    .BackgroundColor(sel ? AnimationEditorChrome.Selection : AnimationEditorChrome.Panel)
                    .Padding(4, 2, 2, 2).RowBetween(3).Enter())
                {
                    Origami.Button(paper, $"gastl_tn{i}", track.Name, () =>
                    {
                        _selectedTrack = idx;
                        _selectedItem = -1;
                    }).Show();
                    Origami.Button(paper, $"gastl_ta{i}", "+", () => AddItemAtPlayhead(asset, idx)).Show();
                    Origami.Button(paper, $"gastl_tm{i}", track.Muted ? "U" : "M", () =>
                    {
                        Undo.Snapshot(asset);
                        track.Muted = !track.Muted;
                    }).Show();
                    Origami.Button(paper, $"gastl_td{i}", "x", () =>
                    {
                        Undo.Snapshot(asset);
                        asset.Tracks.RemoveAt(idx);
                        if (_selectedTrack == idx) { _selectedTrack = -1; _selectedItem = -1; }
                    }).Show();
                }
            }
        }
    }

    private void DrawFrameCanvas(Paper paper, TimelineAbilityAsset asset, float paneW, float height)
    {
        using (paper.Column("gastl_pane").Width(paneW).Height(height).Enter())
        {
            paper.Box("gastl_ruler").Width(paneW).Height(RulerHeight)
                .BackgroundColor(AnimationEditorChrome.Raised)
                .OnClick(0, (_, e) => _playheadFrame = ScreenXToFrame((float)e.RelativePosition.X, paneW, asset.TotalFrames))
                .OnDragStart(_ => _dragKind = DragKind.Scrub)
                .OnDragging(e => _playheadFrame = ScreenXToFrame((float)e.RelativePosition.X, paneW, asset.TotalFrames))
                .OnDragEnd(_ => _dragKind = DragKind.None)
                .OnPostLayout((handle, _) =>
                {
                    paper.Draw(ref handle, (canvas, rect) => PaintRuler(canvas, rect, paneW, asset));
                });

            float sheetH = MathF.Max(40f, height - RulerHeight);
            paper.Box("gastl_sheet").Width(paneW).Height(sheetH)
                .BackgroundColor(AnimationEditorChrome.Canvas)
                .OnClick(0, (_, e) => HandleSheetClick((float)e.RelativePosition.X, (float)e.RelativePosition.Y, paneW, asset))
                .OnDragStart(e => HandleDragStart((float)e.StartPosition.X, (float)e.StartPosition.Y, paneW, asset))
                .OnDragging(e => HandleDragging((float)e.RelativePosition.X, paneW, asset))
                .OnDragEnd(_ => { _dragKind = DragKind.None; _undoArmed = false; })
                .OnPostLayout((handle, _) =>
                {
                    paper.Draw(ref handle, (canvas, rect) => PaintSheet(canvas, rect, paneW, asset));
                });
        }
    }

    private void DrawSelectionInspector(Paper paper, TimelineAbilityAsset asset, float width, float height)
    {
        using (paper.Column("gastl_ins").Width(width).Height(height)
            .BackgroundColor(AnimationEditorChrome.Panel).Padding(6, 6, 4, 4).Enter())
        {
            object? inspected = GetSelectedObject(asset);
            if (inspected != null)
            {
                using (paper.Row("gastl_ins_hdr").Height(26).RowBetween(6).Enter())
                {
                    Origami.Label(paper, "gastl_ins_t", inspected.GetType().Name).Show();
                    if (_selectedTrack >= 0 && _selectedItem >= 0)
                    {
                        Origami.Button(paper, "gastl_del_item", "Delete Item", () => DeleteSelectedItem(asset)).Show();
                    }
                }
                if (inspected is OngoingTaskClip clip)
                {
                    if (clip.Task is AttackWindow2D attack)
                    {
                        int frame = _playheadFrame - clip.StartFrame;
                        bool active = frame >= attack.Start && frame < attack.End && _playheadFrame < clip.EndFrame && frame >= 0;
                        Origami.Label(paper, "gastl_window", $"Local {frame}   {(active ? "ACTIVE" : "inactive")}   [{attack.Start}, {attack.End})").Show();
                        if (attack.Start < 0 || attack.End <= attack.Start || attack.End > clip.DurationFrames)
                            Origami.Label(paper, "gastl_error", "Check active range against clip length").Show();
                        bool Invalid(int start, int end) => start < 0 || end < start || end > clip.DurationFrames;
                        if (Invalid(attack.ComboStart,attack.ComboEnd) || Invalid(attack.CancelStart,attack.CancelEnd) ||
                            Invalid(attack.InvincibleStart,attack.InvincibleEnd) || attack.Repeat < 0 ||
                            (attack.ComboInput >= 0 && string.IsNullOrWhiteSpace(attack.NextCombo)))
                            Origami.Label(paper, "gastl_warn", "Check combo, invulnerability and cancel windows").Show();
                        Origami.Label(paper,"gastl_key","Red hit / Blue guard / Green chain / Gold cancel").Show();
                        if (!Application.IsPlaying)
                        {
                            Origami.Button(paper,"gastl_pose",_previewAttack ? "Stop Scene preview" : "Preview selected actor",
                                () => _previewAttack = !_previewAttack).Show();
                            if (_previewAttack)
                            {
                                var actor = Selection.ActiveObject as GameObject;
                                var preview = actor?.GetComponent(typeof(IAttackPreview2D)) as IAttackPreview2D;
                                string? warning = preview is null ? "Select a Combatant" :
                                    preview.Preview(attack, Math.Clamp(frame,0,clip.DurationFrames-1)/(float)Math.Max(1,asset.FrameRate));
                                if (warning != null) Origami.Label(paper,"gastl_binding",warning).Show();
                            }
                        }
                        using (paper.Row("gastl_seek").Height(24).RowBetween(4).Enter())
                        {
                            Origami.Button(paper, "gastl_prev", "-1", () => _playheadFrame = Math.Max(0, _playheadFrame - 1)).Show();
                            Origami.Button(paper, "gastl_next", "+1", () => _playheadFrame = Math.Min(asset.TotalFrames - 1, _playheadFrame + 1)).Show();
                            Origami.Button(paper, "gastl_set_start", "Start", () =>
                            {
                                Undo.Snapshot(asset);
                                attack.Start = Math.Clamp(frame, 0, clip.DurationFrames - 1);
                                attack.End = Math.Clamp(attack.End, attack.Start + 1, clip.DurationFrames);
                            }).Show();
                            Origami.Button(paper, "gastl_set_end", "End", () =>
                            {
                                Undo.Snapshot(asset);
                                attack.End = Math.Clamp(frame + 1, 1, clip.DurationFrames);
                                attack.Start = Math.Clamp(attack.Start, 0, attack.End - 1);
                            }).Show();
                        }
                    }
                    else Origami.Button(paper, "gastl_attack", "Replace task with 2D attack", () =>
                    {
                        Undo.Snapshot(asset);
                        clip.Label = "2D Attack";
                        clip.Task = new AttackWindow2D { Label = clip.Label, End = clip.DurationFrames };
                    }).Show();
                }
                if (EditorApplication.PropertyGridConfig != null)
                    Origami.PropertyGrid(paper, "gastl_pg", inspected, EditorApplication.PropertyGridConfig).Show();
            }
            else
            {
                Origami.Header(paper, "gastl_asset_hdr", "Ability Settings").Underline().Show();
                if (EditorApplication.PropertyGridConfig != null)
                    Origami.PropertyGrid(paper, "gastl_asset_pg", asset, EditorApplication.PropertyGridConfig).Show();
            }
        }
    }

    private void PaintRuler(Canvas canvas, Rect rect, float width, TimelineAbilityAsset asset)
    {
        FontFile? font = EditorTheme.Font;
        Float2 o = rect.Min;
        int total = Math.Max(1, asset.TotalFrames);
        int step = total <= 15 ? 1 : total <= 60 ? 5 : 10;

        for (int f = 0; f <= total; f += step)
        {
            float x = o.X + FrameToScreenX(f, width, total);
            canvas.BeginPath();
            canvas.SetStrokeColor(AnimationEditorChrome.TextMuted32);
            canvas.SetStrokeWidth(1f);
            canvas.MoveTo(x, o.Y);
            canvas.LineTo(x, o.Y + RulerHeight);
            canvas.Stroke();
            if (font != null)
                canvas.DrawText(f.ToString(), x + 2f, o.Y + 4f, AnimationEditorChrome.Text32, 10f, font);
        }

        float px = o.X + FrameToScreenX(_playheadFrame, width, total);
        canvas.BeginPath();
        canvas.SetStrokeColor(AnimationEditorChrome.Playhead32);
        canvas.SetStrokeWidth(2f);
        canvas.MoveTo(px, o.Y);
        canvas.LineTo(px, o.Y + RulerHeight);
        canvas.Stroke();
    }

    private void PaintSheet(Canvas canvas, Rect rect, float width, TimelineAbilityAsset asset)
    {
        FontFile? font = EditorTheme.Font;
        Float2 o = rect.Min;
        int total = Math.Max(1, asset.TotalFrames);

        for (int t = 0; t < asset.Tracks.Count; t++)
        {
            TimelineAbilityTrack track = asset.Tracks[t];
            float y = o.Y + t * RowHeight;
            canvas.RectFilled(o.X, y, width, RowHeight - 2f, AnimationEditorChrome.TrackRow32);
            Color32 color = TrackColor(track);
            if (track.Muted)
                color = new Color32(100, 100, 106, 180);

            int itemCount = GetItemCount(track);
            for (int i = 0; i < itemCount; i++)
            {
                bool selected = t == _selectedTrack && i == _selectedItem;
                if (TryGetItemSpan(track, i, out int startF, out int endF, out bool isMark, out string label))
                {
                    if (isMark)
                    {
                        float mx = o.X + FrameToScreenX(startF, width, total);
                        float cy = y + RowHeight * 0.5f;
                        canvas.BeginPath();
                        canvas.SetFillColor(selected ? AnimationEditorChrome.Playhead32 : color);
                        canvas.MoveTo(mx, cy - 7f);
                        canvas.LineTo(mx + 6f, cy);
                        canvas.LineTo(mx, cy + 7f);
                        canvas.LineTo(mx - 6f, cy);
                        canvas.ClosePath();
                        canvas.Fill();
                        if (font != null && !string.IsNullOrEmpty(label))
                            canvas.DrawText(label, mx + 8f, y + 6f, color, 9f, font);
                    }
                    else
                    {
                        float x0 = o.X + FrameToScreenX(startF, width, total);
                        float x1 = o.X + FrameToScreenX(endF, width, total);
                        float w = MathF.Max(8f, x1 - x0);
                        canvas.RoundedRectFilled(x0, y + 3f, w, RowHeight - 8f, 3f, color);
                        if (track is OngoingTaskTrack tasks && tasks.Clips[i].Task is AttackWindow2D attack)
                        {
                            void Band(int row, int from, int to, Color32 tint)
                            {
                                if (to <= from) return;
                                float left = o.X + FrameToScreenX(Math.Clamp(startF+from,startF,Math.Max(startF,endF)), width,total);
                                float right = o.X + FrameToScreenX(Math.Clamp(startF+to,startF,Math.Max(startF,endF)), width,total);
                                canvas.RectFilled(left, y+14+row*2, MathF.Max(0,right-left),2,tint);
                            }
                            Band(0,attack.Start,attack.End,new Color32(255,85,75,255));
                            Band(1,attack.InvincibleStart,attack.InvincibleEnd,new Color32(64,175,255,255));
                            Band(2,attack.ComboStart,attack.ComboEnd,new Color32(84,230,121,255));
                            Band(3,attack.CancelStart,attack.CancelEnd,new Color32(255,202,72,255));
                        }
                        if (selected)
                        {
                            canvas.SetStrokeColor(AnimationEditorChrome.Playhead32);
                            canvas.SetStrokeWidth(2f);
                            canvas.RoundedRect(x0, y + 3f, w, RowHeight - 8f, 3f);
                            canvas.Stroke();
                        }
                        if (font != null && !string.IsNullOrEmpty(label))
                            canvas.DrawText(label, x0 + 4f, y + 6f, AnimationEditorChrome.Text32, 9f, font);
                    }
                }
            }
        }

        float px = o.X + FrameToScreenX(_playheadFrame, width, total);
        canvas.BeginPath();
        canvas.SetStrokeColor(AnimationEditorChrome.Playhead32);
        canvas.SetStrokeWidth(1.5f);
        canvas.MoveTo(px, o.Y);
        canvas.LineTo(px, o.Y + MathF.Max(RowHeight, asset.Tracks.Count * RowHeight));
        canvas.Stroke();
    }

    private void HandleSheetClick(float relX, float relY, float paneW, TimelineAbilityAsset asset)
    {
        int trackIdx = (int)(relY / RowHeight);
        if (trackIdx < 0 || trackIdx >= asset.Tracks.Count)
        {
            _selectedTrack = -1;
            _selectedItem = -1;
            return;
        }

        _selectedTrack = trackIdx;
        _selectedItem = HitTestItem(asset.Tracks[trackIdx], relX, paneW, asset.TotalFrames, out _);
    }

    private void HandleDragStart(float relX, float relY, float paneW, TimelineAbilityAsset asset)
    {
        int trackIdx = (int)(relY / RowHeight);
        if (trackIdx < 0 || trackIdx >= asset.Tracks.Count)
        {
            _dragKind = DragKind.Scrub;
            _playheadFrame = ScreenXToFrame(relX, paneW, asset.TotalFrames);
            return;
        }

        int itemIdx = HitTestItem(asset.Tracks[trackIdx], relX, paneW, asset.TotalFrames, out bool hitRightEdge);
        if (itemIdx < 0 || !TryGetItemSpan(asset.Tracks[trackIdx], itemIdx, out int s, out int e, out bool isMark, out _))
        {
            _dragKind = DragKind.Scrub;
            _playheadFrame = ScreenXToFrame(relX, paneW, asset.TotalFrames);
            return;
        }

        _selectedTrack = trackIdx;
        _selectedItem = itemIdx;
        _dragStartFrame = ScreenXToFrame(relX, paneW, asset.TotalFrames);
        _dragOrigStart = s;
        _dragOrigEnd = e;
        _dragKind = (!isMark && hitRightEdge) ? DragKind.TrimEnd : DragKind.MoveItem;
    }

    private void HandleDragging(float relX, float paneW, TimelineAbilityAsset asset)
    {
        int curFrame = ScreenXToFrame(relX, paneW, asset.TotalFrames);
        if (_dragKind == DragKind.Scrub)
        {
            _playheadFrame = curFrame;
            return;
        }

        if (_selectedTrack < 0 || _selectedTrack >= asset.Tracks.Count || _selectedItem < 0)
            return;

        if (!_undoArmed)
        {
            Undo.Snapshot(asset);
            _undoArmed = true;
        }

        int delta = curFrame - _dragStartFrame;
        TimelineAbilityTrack track = asset.Tracks[_selectedTrack];
        if (_dragKind == DragKind.MoveItem)
        {
            int newStart = Math.Clamp(_dragOrigStart + delta, 0, Math.Max(0, asset.TotalFrames - 1));
            int len = Math.Max(1, _dragOrigEnd - _dragOrigStart);
            SetItemSpan(track, _selectedItem, newStart, Math.Min(asset.TotalFrames, newStart + len));
        }
        else if (_dragKind == DragKind.TrimEnd)
        {
            int newEnd = Math.Clamp(_dragOrigEnd + delta, _dragOrigStart + 1, asset.TotalFrames);
            SetItemSpan(track, _selectedItem, _dragOrigStart, newEnd);
        }
    }

    private void AddTrack(TimelineAbilityAsset asset, TimelineAbilityTrack track)
    {
        Undo.Snapshot(asset);
        asset.Tracks.Add(track);
        _selectedTrack = asset.Tracks.Count - 1;
        _selectedItem = -1;
    }

    private void AddItemAtPlayhead(TimelineAbilityAsset asset, int trackIdx)
    {
        if (trackIdx < 0 || trackIdx >= asset.Tracks.Count) return;
        Undo.Snapshot(asset);
        int f = Math.Clamp(_playheadFrame, 0, Math.Max(0, asset.TotalFrames - 1));
        int endF = Math.Min(asset.TotalFrames, f + 6);
        TimelineAbilityTrack track = asset.Tracks[trackIdx];
        switch (track)
        {
            case InstantCueTrack t: t.Marks.Add(new InstantCueMark { Frame = f }); _selectedItem = t.Marks.Count - 1; break;
            case ReleaseEffectTrack t: t.Marks.Add(new ReleaseEffectMark { Frame = f }); _selectedItem = t.Marks.Count - 1; break;
            case InstantTaskTrack t: t.Marks.Add(new InstantTaskMark { Frame = f, Tasks = { new CommitCostAndCooldownTask() } }); _selectedItem = t.Marks.Count - 1; break;
            case DurationalCueTrack t: t.Clips.Add(new DurationalCueClip { StartFrame = f, EndFrame = endF }); _selectedItem = t.Clips.Count - 1; break;
            case SelfBuffTrack t: t.Clips.Add(new SelfBuffClip { StartFrame = f, EndFrame = endF }); _selectedItem = t.Clips.Count - 1; break;
            case OngoingTaskTrack t: t.Clips.Add(new OngoingTaskClip { StartFrame = f, EndFrame = endF, Task = new ComboWindowTask() }); _selectedItem = t.Clips.Count - 1; break;
        }
        _selectedTrack = trackIdx;
    }

    private void DeleteSelectedItem(TimelineAbilityAsset asset)
    {
        if (_selectedTrack < 0 || _selectedTrack >= asset.Tracks.Count || _selectedItem < 0) return;
        Undo.Snapshot(asset);
        TimelineAbilityTrack track = asset.Tracks[_selectedTrack];
        switch (track)
        {
            case InstantCueTrack t when _selectedItem < t.Marks.Count: t.Marks.RemoveAt(_selectedItem); break;
            case ReleaseEffectTrack t when _selectedItem < t.Marks.Count: t.Marks.RemoveAt(_selectedItem); break;
            case InstantTaskTrack t when _selectedItem < t.Marks.Count: t.Marks.RemoveAt(_selectedItem); break;
            case DurationalCueTrack t when _selectedItem < t.Clips.Count: t.Clips.RemoveAt(_selectedItem); break;
            case SelfBuffTrack t when _selectedItem < t.Clips.Count: t.Clips.RemoveAt(_selectedItem); break;
            case OngoingTaskTrack t when _selectedItem < t.Clips.Count: t.Clips.RemoveAt(_selectedItem); break;
        }
        _selectedItem = -1;
    }

    private object? GetSelectedObject(TimelineAbilityAsset asset)
    {
        if (_selectedTrack < 0 || _selectedTrack >= asset.Tracks.Count) return null;
        TimelineAbilityTrack track = asset.Tracks[_selectedTrack];
        if (_selectedItem < 0) return track;
        return track switch
        {
            InstantCueTrack t when _selectedItem < t.Marks.Count => t.Marks[_selectedItem],
            ReleaseEffectTrack t when _selectedItem < t.Marks.Count => t.Marks[_selectedItem],
            InstantTaskTrack t when _selectedItem < t.Marks.Count => t.Marks[_selectedItem],
            DurationalCueTrack t when _selectedItem < t.Clips.Count => t.Clips[_selectedItem],
            SelfBuffTrack t when _selectedItem < t.Clips.Count => t.Clips[_selectedItem],
            OngoingTaskTrack t when _selectedItem < t.Clips.Count => t.Clips[_selectedItem],
            _ => track,
        };
    }

    private static int HitTestItem(TimelineAbilityTrack track, float relX, float paneW, int totalFrames, out bool hitRightEdge)
    {
        hitRightEdge = false;
        int count = GetItemCount(track);
        for (int i = 0; i < count; i++)
        {
            if (!TryGetItemSpan(track, i, out int s, out int e, out bool isMark, out _))
                continue;
            float x0 = FrameToScreenX(s, paneW, totalFrames);
            if (isMark)
            {
                if (MathF.Abs(relX - x0) <= 8f)
                    return i;
            }
            else
            {
                float x1 = MathF.Max(x0 + 8f, FrameToScreenX(e, paneW, totalFrames));
                if (relX >= x0 && relX <= x1)
                {
                    hitRightEdge = MathF.Abs(relX - x1) <= 6f;
                    return i;
                }
            }
        }
        return -1;
    }

    private static int GetItemCount(TimelineAbilityTrack track) => track switch
    {
        InstantCueTrack t => t.Marks.Count,
        ReleaseEffectTrack t => t.Marks.Count,
        InstantTaskTrack t => t.Marks.Count,
        DurationalCueTrack t => t.Clips.Count,
        SelfBuffTrack t => t.Clips.Count,
        OngoingTaskTrack t => t.Clips.Count,
        _ => 0,
    };

    private static bool TryGetItemSpan(TimelineAbilityTrack track, int i, out int start, out int end, out bool isMark, out string label)
    {
        start = end = 0;
        isMark = false;
        label = "";
        switch (track)
        {
            case InstantCueTrack t when i < t.Marks.Count:
                start = end = t.Marks[i].Frame; isMark = true; label = t.Marks[i].Label; return true;
            case ReleaseEffectTrack t when i < t.Marks.Count:
                start = end = t.Marks[i].Frame; isMark = true; label = t.Marks[i].Label; return true;
            case InstantTaskTrack t when i < t.Marks.Count:
                start = end = t.Marks[i].Frame; isMark = true; label = t.Marks[i].Label; return true;
            case DurationalCueTrack t when i < t.Clips.Count:
                start = t.Clips[i].StartFrame; end = t.Clips[i].EndFrame; label = t.Clips[i].Label; return true;
            case SelfBuffTrack t when i < t.Clips.Count:
                start = t.Clips[i].StartFrame; end = t.Clips[i].EndFrame; label = t.Clips[i].Label; return true;
            case OngoingTaskTrack t when i < t.Clips.Count:
                start = t.Clips[i].StartFrame; end = t.Clips[i].EndFrame; label = t.Clips[i].Label; return true;
            default:
                return false;
        }
    }

    private static void SetItemSpan(TimelineAbilityTrack track, int i, int start, int end)
    {
        switch (track)
        {
            case InstantCueTrack t when i < t.Marks.Count: t.Marks[i].Frame = start; break;
            case ReleaseEffectTrack t when i < t.Marks.Count: t.Marks[i].Frame = start; break;
            case InstantTaskTrack t when i < t.Marks.Count: t.Marks[i].Frame = start; break;
            case DurationalCueTrack t when i < t.Clips.Count: t.Clips[i].StartFrame = start; t.Clips[i].EndFrame = Math.Max(start + 1, end); break;
            case SelfBuffTrack t when i < t.Clips.Count: t.Clips[i].StartFrame = start; t.Clips[i].EndFrame = Math.Max(start + 1, end); break;
            case OngoingTaskTrack t when i < t.Clips.Count: t.Clips[i].StartFrame = start; t.Clips[i].EndFrame = Math.Max(start + 1, end); break;
        }
    }

    private static float FrameToScreenX(int frame, float width, int totalFrames)
    {
        float usable = MathF.Max(1f, width - 16f);
        return 8f + (usable * frame / Math.Max(1, totalFrames));
    }

    private static int ScreenXToFrame(float relX, float width, int totalFrames)
    {
        float usable = MathF.Max(1f, width - 16f);
        float norm = Math.Clamp((relX - 8f) / usable, 0f, 1f);
        return Math.Clamp((int)MathF.Round(norm * totalFrames), 0, Math.Max(0, totalFrames - 1));
    }

    private static Color32 TrackColor(TimelineAbilityTrack track) => track switch
    {
        ReleaseEffectTrack => new Color32(232, 93, 93, 255),
        SelfBuffTrack => new Color32(82, 183, 136, 255),
        InstantCueTrack => new Color32(244, 196, 78, 255),
        DurationalCueTrack => new Color32(235, 148, 66, 255),
        InstantTaskTrack => new Color32(100, 181, 246, 255),
        OngoingTaskTrack => new Color32(165, 126, 232, 255),
        _ => new Color32(160, 160, 168, 255),
    };
}
