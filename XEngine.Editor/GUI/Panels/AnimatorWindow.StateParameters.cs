using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private enum StateBinding { Speed, Time, Cycle, Mirror }

    private static string BindingName(AnimatorController.State state, StateBinding binding) => binding switch
    {
        StateBinding.Speed => state.SpeedMultiplierParameter,
        StateBinding.Time => state.TimeParameter,
        StateBinding.Cycle => state.CycleOffsetParameter,
        _ => state.MirrorParameter,
    };

    private static bool BindingActive(AnimatorController.State state, StateBinding binding)
    {
        bool? active = binding switch
        {
            StateBinding.Speed => state.SpeedParameterActive,
            StateBinding.Time => state.TimeParameterActive,
            StateBinding.Cycle => state.CycleOffsetParameterActive,
            _ => state.MirrorParameterActive,
        };
        return active ?? !string.IsNullOrEmpty(BindingName(state, binding));
    }

    private static void SetBindingName(AnimatorController.State state, StateBinding binding, string value)
    {
        switch (binding)
        {
            case StateBinding.Speed: state.SpeedMultiplierParameter = value; break;
            case StateBinding.Time: state.TimeParameter = value; break;
            case StateBinding.Cycle: state.CycleOffsetParameter = value; break;
            case StateBinding.Mirror: state.MirrorParameter = value; break;
        }
    }

    /// <summary>
    /// Unity enables Mirror and Foot IK only when the state's effective motion is empty or
    /// known to be Humanoid. A BlendTree does not expose an equivalent capability flag here;
    /// unresolved clips are also unknown, so keep those controls available rather than guessing.
    /// </summary>
    internal static bool HumanoidSettingsEnabled(AnimatorController.State state)
    {
        IAssetRef? motion = AnimatorMotionResources.SelectedMotion(state);
        if (motion is not AssetRef<AnimationClip> reference) return true;

        AnimationClip? clip = reference.ResWeak;
        if (clip is { IsDisposed: false }) return clip.IsHumanoid;

        Guid id = reference.AssetID;
        if (id != Guid.Empty && AssetDatabase.GetCached(id) is AnimationClip cached && !cached.IsDisposed)
            return cached.IsHumanoid;

        return true;
    }

    private void DrawStateParameterRows(Paper paper, float width, StateInspectorTarget target)
    {
        var state = target.State;
        bool humanoidSettingsEnabled = HumanoidSettingsEnabled(state);
        float body = Math.Max(0, width - 22), labelWidth = Math.Min(150, body * .45f);
        using (paper.Column("state_values").Width(width).Height(UnitValue.Auto).Padding(18, 4, 0, 0).Enter())
        {
            using (paper.Row("state_speed").Size(body, 18).Margin(0, 0, 0, 2).Clip().Enter())
            {
                Label("speed_label", "Speed", labelWidth);
                Origami.NumericField(paper, "anim_ins_sp", state.Speed,
                    v => { if (float.IsFinite(v)) target.Change(() => state.Speed = v); }).Width(Math.Max(0, body - labelWidth)).Height(18).Show();
            }
            BindingRow(StateBinding.Speed, "Multiplier", AnimatorParameterType.Float, 15);
            BindingRow(StateBinding.Time, "Motion Time", AnimatorParameterType.Float, 15);
            BindingRow(StateBinding.Cycle, "Cycle Offset", AnimatorParameterType.Float, 15);
            BindingRow(StateBinding.Mirror, "Mirror", AnimatorParameterType.Bool, 15, humanoidSettingsEnabled);
            BoolRow("foot_ik", "Foot IK", state.IKOnFeet, value => state.IKOnFeet = value, humanoidSettingsEnabled);
            BoolRow("write_defaults", "Write Defaults", state.WriteDefaults, value => state.WriteDefaults = value);
            BoolRow("state_loop", "Loop", state.IsLooping, value => state.IsLooping = value);
        }

        void Label(string id, string text, float w, bool disabled = false)
            => paper.Box(id).Size(Math.Max(0, w), 18).IsNotInteractable().Text(text, EditorTheme.DefaultFont!)
                .FontSize(12).TextColor(Color.FromArgb(disabled ? 128 : 255, 196, 196, 196)).Alignment(TextAlignment.MiddleLeft).TextTruncate();

        void BoolRow(string id, string label, bool value, Action<bool> setter, bool enabled = true)
        {
            using (paper.Row(id).Size(body, 18).Margin(0, 0, 0, 2).Clip().Enter())
            {
                Label(id + "_label", label, labelWidth, !enabled);
                Origami.Checkbox(paper, id + "_value", value, v =>
                {
                    if (!enabled || id == "foot_ik" && !HumanoidSettingsEnabled(state)) return;
                    target.Change(() => setter(v));
                }).Disabled(!enabled).Show();
            }
        }

        void BindingRow(StateBinding binding, string label, AnimatorParameterType type, float indent, bool enabled = true)
        {
            bool active = BindingActive(state, binding); string current = BindingName(state, binding);
            var parameters = new List<AnimatorController.Parameter>(); var names = new List<string>();
            int selected = -1;
            for (int i = 0; i < target.Controller.Parameters.Count; i++)
            {
                var parameter = target.Controller.Parameters[i]; if (parameter.Type != type) continue;
                if (parameter.Name == current) selected = names.Count;
                parameters.Add(parameter); names.Add(parameter.Name);
            }
            bool error = active && names.Count == 0;
            float toggleWidth = Math.Min(body, body >= 240 ? 100 : 76);
            float main = Math.Max(0, body - toggleWidth), indentedLabel = Math.Max(0, Math.Min(labelWidth - indent, main * .55f));
            string id = "binding_" + binding;
            using (paper.Row(id).Width(body).Height(UnitValue.Auto).MinHeight(18).Margin(0, 0, 0, 2).Clip().Enter())
            {
                using (paper.Row(id + "_main").Width(main).Height(UnitValue.Auto).MinHeight(18).Padding(Math.Min(indent, main), 0, 0, 0).Clip().Enter())
                {
                    if (!error) Label(id + "_label", label, indentedLabel, !enabled || binding == StateBinding.Speed && !active);
                    float control = Math.Max(0, main - Math.Min(indent, main) - (error ? 0 : indentedLabel));
                    if (error)
                    {
                        string message = "Must have at least one Parameter of type " + type + " in the Animator Controller";
                        paper.Box(id + "_error").Width(control).Height(UnitValue.Auto).MinHeight(38).Padding(3, 3, 2, 2).IsNotInteractable()
                            .BackgroundColor(Color.FromArgb(80, 44, 44)).Text(message, EditorTheme.DefaultFont!)
                            .FontSize(11).TextColor(Color.FromArgb(235, 185, 185)).Wrap(XEngine.Scribe.TextWrapMode.Wrap).Tooltip(message);
                    }
                    else if (binding == StateBinding.Speed || active)
                    {
                        Origami.Dropdown(paper, id + "_parameter", selected, index =>
                        {
                            if (!enabled || binding == StateBinding.Mirror && !HumanoidSettingsEnabled(state)
                                || !active || !BindingActive(state, binding) || BindingName(state, binding) != current
                                || (uint)index >= (uint)parameters.Count) return;
                            var parameter = parameters[index];
                            if (!target.Controller.Parameters.Contains(parameter) || parameter.Name != names[index] || parameter.Type != type) return;
                            target.Change(() => SetBindingName(state, binding, names[index]));
                        }, names.ToArray()).Display(index => (uint)index < (uint)names.Count ? names[index] : current)
                            .TriggerText(selected < 0 ? current : names[selected]).Width(control).Height(18).ItemHeight(18).Disabled(!active || !enabled).Show();
                    }
                    else if (binding == StateBinding.Cycle)
                    {
                        Origami.NumericField(paper, "anim_ins_scov", state.CycleOffset, v =>
                        { if (float.IsFinite(v)) target.Change(() => state.CycleOffset = v); }).Width(control).Height(18).Show();
                    }
                    else if (binding == StateBinding.Mirror)
                        Origami.Checkbox(paper, "anim_ins_smi", state.Mirror, v =>
                        {
                            if (!enabled || !HumanoidSettingsEnabled(state)) return;
                            target.Change(() => state.Mirror = v);
                        }).Disabled(!enabled).Show();
                }
                using (paper.Row(id + "_toggle_slot").Size(toggleWidth, 18).Clip().Enter())
                    Origami.Checkbox(paper, id + "_active", active, value =>
                    {
                        if (!enabled || binding == StateBinding.Mirror && !HumanoidSettingsEnabled(state)
                            || BindingActive(state, binding) != active || BindingName(state, binding) != current) return;
                        if (value && parameters.Count > 0)
                        {
                            int candidate = selected < 0 ? 0 : selected;
                            var parameter = parameters[candidate];
                            if (!target.Controller.Parameters.Contains(parameter) || parameter.Type != type || parameter.Name != names[candidate]) return;
                        }
                        else if (value)
                        {
                            for (int i = 0; i < target.Controller.Parameters.Count; i++)
                                if (target.Controller.Parameters[i].Type == type) return;
                        }
                        target.Change(() =>
                        {
                            switch (binding)
                            {
                                case StateBinding.Speed: state.SpeedParameterActive = value; break;
                                case StateBinding.Time: state.TimeParameterActive = value; break;
                                case StateBinding.Cycle: state.CycleOffsetParameterActive = value; break;
                                case StateBinding.Mirror: state.MirrorParameterActive = value; break;
                            }
                            if (value && selected < 0 && parameters.Count > 0)
                            {
                                var parameter = parameters[0];
                                if (target.Controller.Parameters.Contains(parameter) && parameter.Type == type && parameter.Name == names[0])
                                    SetBindingName(state, binding, parameter.Name);
                            }
                            _stateBindingEpoch++;
                        });
                    }).Disabled(!enabled).LabelRight("Parameter").Show();
            }
        }
    }
}
