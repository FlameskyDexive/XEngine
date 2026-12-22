using System;
using System.Collections.Generic;

using XEngine.Animation;
using XEngine.Echo;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.PropertyEditors;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

using ClipDef = XEngine.Editor.Importers.ModelAnimationClipSettings.ModelClipImportDefinition;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private EchoObject? _clipDefinitionsSetting;
    private readonly List<ClipDef> _clipDefs = new();
    private bool _clipDefsInitializedFromClips;
    private static readonly AssetRefPropertyEditor s_clipMaskField = new();

    private void ReadAnimationClipSettings(EchoObject settings)
    {
        _clipDefinitionsSetting = settings.TryGet(ModelAnimationClipSettings.SettingsKey, out var raw)
            ? raw.Clone()
            : null;
        _clipDefs.Clear();
        _clipDefsInitializedFromClips = false;
        if (_clipDefinitionsSetting is { TagType: EchoType.List })
        {
            _clipDefs.AddRange(ModelAnimationClipSettings.FromEcho(_clipDefinitionsSetting));
            _clipDefsInitializedFromClips = _clipDefs.Count > 0;
        }
    }

    private void WriteAnimationClipSettings(EchoObject settings)
    {
        if (_clipDefinitionsSetting != null)
            settings[ModelAnimationClipSettings.SettingsKey] = _clipDefinitionsSetting.Clone();
    }

    private void EnsureClipDefsPopulated()
    {
        if (_clipDefsInitializedFromClips || _clips.Count == 0)
            return;
        _clipDefs.Clear();
        _clipDefs.AddRange(ModelAnimationClipSettings.BuildDefaultsFromClips(_clips));
        _clipDefsInitializedFromClips = true;
    }

    private void CommitClipDefs(ModelImportSettingsSession session)
    {
        _clipDefinitionsSetting = ModelAnimationClipSettings.ToEcho(_clipDefs);
        SettingsChanged(session);
    }

    private void DrawAnimationClipsSection(Paper paper, string id, OrigamiMetrics m, ModelImportSettingsSession session)
    {
        EnsureClipDefsPopulated();

        EditorGUI.SectionHeader(paper, $"{id}_h_clips", "Clips");

        using (paper.Row($"{id}_cliphdr").Height(22)
            .Margin(m.PaddingLarge, m.PaddingLarge, 0, 0)
            .BackgroundColor(AnimationEditorChrome.Raised).Enter())
        {
            Origami.Label(paper, $"{id}_ch_n", "Clips").Show();
            paper.Box($"{id}_ch_sp").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
            Origami.Label(paper, $"{id}_ch_s", "Start").Show();
            Origami.Label(paper, $"{id}_ch_e", "End").Show();
        }

        if (_clips.Count == 0 && _clipDefs.Count == 0)
        {
            Origami.Label(paper, $"{id}_noclip", "No animation clips in this model.").Show();
            return;
        }

        int count = _clipDefs.Count > 0 ? _clipDefs.Count : _clips.Count;
        _selectedClipIndex = Math.Clamp(_selectedClipIndex, 0, Math.Max(0, count - 1));

        for (int i = 0; i < count; i++)
        {
            int idx = i;
            bool selected = idx == _selectedClipIndex;
            string name = _clipDefs.Count > idx ? _clipDefs[idx].Name : _clips[idx].Name;
            float start = _clipDefs.Count > idx ? _clipDefs[idx].FirstFrame : ModelImportEditorModel.ClipStartFrame(_clips[idx]);
            float end = _clipDefs.Count > idx ? _clipDefs[idx].LastFrame : ModelImportEditorModel.ClipEndFrame(_clips[idx]);

            using (paper.Row($"{id}_clip{idx}").Height(22)
                .Margin(m.PaddingLarge, m.PaddingLarge, 0, 0)
                .BackgroundColor(selected ? AnimationEditorChrome.Selection : AnimationEditorChrome.Panel)
                .Padding(8, 4, 0, 0)
                .OnClick(0, (_, _) => { if (Owns(session)) _selectedClipIndex = idx; })
                .Enter())
            {
                Origami.Label(paper, $"{id}_cn{idx}", string.IsNullOrWhiteSpace(name) ? $"Clip_{idx}" : name).Show();
                paper.Box($"{id}_csp{idx}").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
                Origami.Label(paper, $"{id}_cs{idx}", start.ToString("0.0")).Show();
                Origami.Label(paper, $"{id}_ce{idx}", end.ToString("0.0")).Show();
            }
        }

        // Unity 7 Clips list footer: + (split/add clip) and - (remove clip)
        using (paper.Row($"{id}_clip_bar").Height(24).Margin(m.PaddingLarge, m.PaddingLarge, 2, 4).RowBetween(4).Enter())
        {
            paper.Box($"{id}_clip_bar_sp").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
            Origami.Button(paper, $"{id}_clip_add", "+", () =>
            {
                if (!Owns(session) || _clipDefs.Count == 0) return;
                ClipDef src = _clipDefs[Math.Clamp(_selectedClipIndex, 0, _clipDefs.Count - 1)].Clone();
                src.Name = $"{src.Name}_{_clipDefs.Count}";
                _clipDefs.Add(src);
                _selectedClipIndex = _clipDefs.Count - 1;
                CommitClipDefs(session);
            }).Width(26).Height(20).Tooltip("Add / split animation clip").Show();

            Origami.Button(paper, $"{id}_clip_remove", "-", () =>
            {
                if (!Owns(session) || _clipDefs.Count <= 1) return;
                int removeIdx = Math.Clamp(_selectedClipIndex, 0, _clipDefs.Count - 1);
                _clipDefs.RemoveAt(removeIdx);
                _selectedClipIndex = Math.Clamp(_selectedClipIndex, 0, _clipDefs.Count - 1);
                CommitClipDefs(session);
            }).Width(26).Height(20).Disabled(_clipDefs.Count <= 1).Tooltip("Remove selected animation clip").Show();
        }

        if (_clipDefs.Count == 0)
            return;

        int sel = Math.Clamp(_selectedClipIndex, 0, _clipDefs.Count - 1);
        ClipDef current = _clipDefs[sel];
        string cid = $"{id}_cdef_{sel}";

        EditorGUI.Row(paper, $"{cid}_name", "Name", () =>
            Origami.TextField(paper, $"{cid}_name_v", current.Name, v =>
            {
                if (!Owns(session) || v == current.Name) return;
                current.Name = v ?? "";
                CommitClipDefs(session);
            }).Show());

        EditorGUI.Row(paper, $"{cid}_start", "Start", () =>
            Origami.NumericField<float>(paper, $"{cid}_start_v", current.FirstFrame, v =>
            {
                if (!Owns(session) || !float.IsFinite(v)) return;
                float clamped = MathF.Max(0f, v);
                if (clamped == current.FirstFrame) return;
                current.FirstFrame = clamped;
                if (current.LastFrame < clamped) current.LastFrame = clamped;
                CommitClipDefs(session);
            }).Show());

        EditorGUI.Row(paper, $"{cid}_end", "End", () =>
            Origami.NumericField<float>(paper, $"{cid}_end_v", current.LastFrame, v =>
            {
                if (!Owns(session) || !float.IsFinite(v)) return;
                float clamped = MathF.Max(current.FirstFrame, v);
                if (clamped == current.LastFrame) return;
                current.LastFrame = clamped;
                CommitClipDefs(session);
            }).Show());

        EditorGUI.Row(paper, $"{cid}_loop", "Loop Time", () =>
            Origami.Toggle(paper, $"{cid}_loop_v", current.LoopTime, v =>
            {
                if (!Owns(session) || v == current.LoopTime) return;
                current.LoopTime = v;
                CommitClipDefs(session);
            }).Show());

        if (current.LoopTime)
        {
            using (paper.Column($"{cid}_loop_sub").Height(UnitValue.Auto).Padding(14, 0, 0, 0).Enter())
            {
                EditorGUI.Row(paper, $"{cid}_loop_pose", "Loop Pose", () =>
                    Origami.Toggle(paper, $"{cid}_loop_pose_v", current.LoopPose, v =>
                    {
                        if (!Owns(session) || v == current.LoopPose) return;
                        current.LoopPose = v;
                        CommitClipDefs(session);
                    }).Show());

                EditorGUI.Row(paper, $"{cid}_cycle_offset", "Cycle Offset", () =>
                    Origami.NumericField<float>(paper, $"{cid}_cycle_offset_v", current.CycleOffset, v =>
                    {
                        if (!Owns(session) || !float.IsFinite(v) || v == current.CycleOffset) return;
                        current.CycleOffset = v;
                        CommitClipDefs(session);
                    }).Show());
            }
        }

        s_clipMaskField.Draw(paper, $"{cid}_mask", "Mask", new AssetRef<AvatarMask>(current.MaskGuid), value =>
        {
            if (!Owns(session)) return;
            Guid nextGuid = value is AssetRef<AvatarMask> maskRef ? maskRef.AssetID : Guid.Empty;
            if (nextGuid == current.MaskGuid) return;
            current.MaskGuid = nextGuid;
            CommitClipDefs(session);
        }, compact: true);

        Origami.Foldout(paper, $"{cid}_events_fold", $"Events ({current.Events.Count})")
            .DefaultExpanded(current.Events.Count > 0).AnimateExpansion(false)
            .Body(() =>
            {
                for (int e = 0; e < current.Events.Count; e++)
                {
                    int evIdx = e;
                    AnimationClipEvent ev = current.Events[evIdx];
                    string eid = $"{cid}_ev_{evIdx}";
                    EditorGUI.Row(paper, $"{eid}_fn", $"{evIdx}: Function", () =>
                        Origami.TextField(paper, $"{eid}_fn_v", ev.FunctionName ?? "", v =>
                        {
                            if (!Owns(session) || evIdx >= current.Events.Count) return;
                            ev.FunctionName = v ?? "";
                            current.Events[evIdx] = ev;
                            CommitClipDefs(session);
                        }).Show());
                    EditorGUI.Row(paper, $"{eid}_t", "Time (s)", () =>
                        Origami.NumericField<float>(paper, $"{eid}_t_v", ev.Time, v =>
                        {
                            if (!Owns(session) || !float.IsFinite(v) || evIdx >= current.Events.Count) return;
                            ev.Time = MathF.Max(0f, v);
                            current.Events[evIdx] = ev;
                            CommitClipDefs(session);
                        }).Show());
                    Origami.Button(paper, $"{eid}_rm", $"{EditorIcons.Trash}  Remove Event", () =>
                    {
                        if (!Owns(session) || evIdx < 0 || evIdx >= current.Events.Count) return;
                        current.Events.RemoveAt(evIdx);
                        CommitClipDefs(session);
                    }).Show();
                }

                Origami.Button(paper, $"{cid}_ev_add", $"{EditorIcons.Plus}  Add Event", () =>
                {
                    if (!Owns(session)) return;
                    current.Events.Add(new AnimationClipEvent { Time = 0f, FunctionName = "" });
                    CommitClipDefs(session);
                }).Show();
            });
    }
}
