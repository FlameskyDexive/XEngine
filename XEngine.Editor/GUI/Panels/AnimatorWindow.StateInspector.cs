using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private void DrawStateInspector(Paper paper, float w, AnimatorController.State s, Func<bool>? presentationIsCurrent)
    {
        if (_selectedLayerIndex != AnimatorControllerEditGraph.ClampLayer(_controller!, _selectedLayerIndex)) return;
        var target = new StateInspectorTarget(this, paper, s, presentationIsCurrent);
        if (!target.IsCurrent) return;
        if (!ReferenceEquals(_behaviourPickerState, s) || !ReferenceEquals(_behaviourPickerController, _controller)) _behaviourPicker = false;
        using (paper.Column("anim_ins_s_" + _stateBindingEpoch).Width(w).Height(UnitValue.Auto).Enter())
        {
            DrawStateHeader(paper, w, target);
            DrawStateMotion(paper, w, target);
            DrawStateParameterRows(paper, w, target);
            DrawStateTransitionsList(paper, w, s, target);
            DrawStateBehaviours(paper, w, target);
        }
    }

    /// <summary>Unity's state-inspector Transitions list: this state's outgoing edges with the
    /// Solo/Mute column header; clicking one selects it so the transition inspector opens.</summary>
    private void DrawStateTransitionsList(Paper paper, float w, AnimatorController.State s, StateInspectorTarget target)
    {
        if (_controller == null) return;
        var identity = new TransitionListIdentity(target);
        _transitionListGeometry.Reset(identity.Count);
        using (paper.Row("anim_ins_trh").Width(w).Height(22).ColBetween(8).Enter())
        {
            Origami.Label(paper, "anim_ins_trhl", "Transitions").Show();
            paper.Box("anim_ins_trhs").Width(UnitValue.Stretch()).Height(1);
            Origami.Label(paper, "anim_ins_trhc_solo", "Solo").TextColor(EditorTheme.InkFaint).FontSize(EditorTheme.FontSize - 1).Show();
            Origami.Label(paper, "anim_ins_trhc_mute", "Mute").TextColor(EditorTheme.InkFaint).FontSize(EditorTheme.FontSize - 1).Show();
        }
        if (s.TransitionNames.Count == 0)
        {
            using (paper.Row("anim_ins_tre_r").Width(w).Height(20)
                .BackgroundColor(AnimationEditorChrome.Canvas).Enter())
            {
                Origami.Label(paper, "anim_ins_tre", "List is Empty").Show();
                paper.Box("anim_ins_tre_s").Width(UnitValue.Stretch()).Height(1);
                Origami.Label(paper, "anim_ins_tre_add", "−").TextColor(EditorTheme.InkFaint).Show();
            }
            return;
        }
        bool hasListSelection = _transitionListSelectionState == s.Name && _transitionListSelection.Count > 0;
        if (hasListSelection)
        {
            string[] selected = _transitionListSelection.ToArray();
            using (paper.Row("anim_ins_tr_actions").Width(w).Height(22).ColBetween(4).Enter())
            {
                paper.Box("anim_ins_tr_action_spacer").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
                Origami.Button(paper, "anim_ins_tr_edit_selected", $"Edit Selected ({selected.Length})",
                    () => OpenTransitionListSelection(identity)).Height(18).Show();
                Origami.Button(paper, "anim_ins_tr_delete_selected", "Delete",
                    () => DeleteTransitionListSelection(identity, selected)).Height(18).Show();
            }
        }
        for (int i = 0; i < identity.Count; i++)
        {
            string name = identity.NameAt(i);
            var t = FindTransition(name);
            if (t == null) continue;
            int idx = i;
            bool OwnsTransition() => identity.IsCurrent && idx < s.TransitionNames.Count && s.TransitionNames[idx] == name
                && ReferenceEquals(FindTransition(name), t);
            string dest = string.IsNullOrEmpty(t.DestinationStateName) ? "Exit" : t.DestinationStateName;
            bool selected = _transitionListSelectionState == s.Name && _transitionListSelection.Contains(name);
            var row = paper.Row($"anim_ins_tr{i}_{_stateBindingEpoch}").Width(w).Height(20).ColBetween(4)
                .BackgroundColor(selected ? Color.FromArgb(44, 93, 135) : AnimationEditorChrome.Canvas);
            row.OnPostLayout((_, rect) => _transitionListGeometry.Set(idx, (float)rect.Min.X, (float)rect.Min.Y,
                (float)rect.Size.X, (float)rect.Size.Y));
            using (row.Enter())
            {
                var drag = paper.Box($"anim_ins_tr_drag{idx}").Size(14, 18)
                    .Text("⋮", EditorTheme.DefaultFont!).FontSize(13).TextColor(EditorTheme.InkFaint)
                    .Alignment(TextAlignment.MiddleCenter).Tooltip("Drag to change transition priority");
                if (CanReorderStateTransitions && identity.IsCurrent)
                {
                    var payload = new TransitionListReorderPayload(this, identity, name);
                    drag.OnDragStart(payload, (p, _) =>
                    {
                        if (p.IsCurrent) DragDrop.StartDrag(p);
                    }).OnDragEnd(e => FinishTransitionListReorder(paper, e.PointerPosition));
                }
                else drag.IsNotInteractable();

                Origami.Button(paper, $"anim_ins_trb{idx}", $"{s.Name} → {dest}", () =>
                {
                    if (OwnsTransition() && !Modal.IsOpen)
                        SelectTransitionListRow(identity, name,
                            paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl),
                            paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift));
                }).Width(UnitValue.Stretch()).Height(18).Ghost().Show();
                Origami.Checkbox(paper, $"anim_ins_trsolo{idx}", t.Solo, v => { if (OwnsTransition()) target.Change(() => t.Solo = v); }).Show();
                Origami.Checkbox(paper, $"anim_ins_trmute{idx}", t.Mute, v => { if (OwnsTransition()) target.Change(() => t.Mute = v); }).Show();
                string[] deleteNames = selected && _transitionListSelection.Count > 1
                    ? _transitionListSelection.ToArray()
                    : new[] { name };
                Origami.Button(paper, $"anim_ins_trdelete{idx}", "×",
                    () => DeleteTransitionListSelection(identity, deleteNames)).Show();
            }
        }
        DrawTransitionListReorderFeedback(paper);
    }

    private static string ShortBehaviourName(string typeName)
    {
        int comma = typeName.IndexOf(',');
        string full = comma >= 0 ? typeName[..comma].Trim() : typeName;
        int dot = full.LastIndexOf('.');
        return dot >= 0 ? full[(dot + 1)..] : full;
    }

    private static void EnsureBehaviourTypes()
    {
        if (_behaviourTypes != null) return;
        var list = new List<Type>();
        foreach (Type type in EditorUtils.GetAllTypes())
        {
            if (!typeof(StateMachineBehaviour).IsAssignableFrom(type) || type.IsAbstract)
                continue;
            list.Add(type);
        }
        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        _behaviourTypes = list;
    }

}
