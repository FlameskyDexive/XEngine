using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Runtime;

namespace XEngine.Editor.AnimationEditor;

internal static class AnimatorParameterEditing
{
    internal sealed record Reference(string Label, EngineObject Owner, Action<string> Set);

    internal static string UniqueName(AnimatorController controller, AnimatorController.Parameter? except, string requested)
    {
        string unique = requested;
        for (int suffix = 1; Exists(unique); suffix++) unique = requested + " " + suffix;
        return unique;
        bool Exists(string name)
        {
            for (int i = 0; i < controller.Parameters.Count; i++)
                if (!ReferenceEquals(except, controller.Parameters[i]) && controller.Parameters[i].Name == name) return true;
            return false;
        }
    }

    // Only matching references are materialized, on explicit rename/delete inspection.
    // External and nested BlendTrees retain their own Undo/asset ownership.
    internal static List<Reference> References(AnimatorController controller, string name)
    {
        var result = new List<Reference>();
        var trees = new HashSet<BlendTree>(); var machines = new HashSet<AnimatorController.StateMachine>();
        for (int i = 0; i < controller.Layers.Count; i++)
        {
            var layer = controller.Layers[i];
            Add(layer.WeightParameterName, "Layer '" + layer.Name + "' Weight", controller, v => layer.WeightParameterName = v);
        }
        int count = AnimatorControllerEditGraph.EffectiveLayerCount(controller);
        for (int i = 0; i < count; i++) Walk(AnimatorControllerEditGraph.EffectiveRoot(controller, i), AnimatorControllerEditGraph.LayerName(controller, i));
        return result;

        void Add(string value, string label, EngineObject owner, Action<string> set)
        { if (value == name) result.Add(new(label, owner, set)); }
        void Walk(AnimatorController.StateMachine machine, string path)
        {
            if (!machines.Add(machine)) return;
            for (int i = 0; i < machine.States.Count; i++)
            {
                var state = machine.States[i]; string label = "State '" + path + "/" + state.Name + "' ";
                Add(state.SpeedMultiplierParameter, label + "Speed", controller, v => state.SpeedMultiplierParameter = v);
                Add(state.MirrorParameter, label + "Mirror", controller, v => state.MirrorParameter = v);
                Add(state.CycleOffsetParameter, label + "Cycle Offset", controller, v => state.CycleOffsetParameter = v);
                Add(state.TimeParameter, label + "Time", controller, v => state.TimeParameter = v);
                for (int j = 0; j < state.Curves.Count; j++)
                { var curve = state.Curves[j]; Add(curve.ParameterName, label + "Curve", controller, v => curve.ParameterName = v); }
                if (BlendTreeEditorModel.GetTree(state) is { } tree) Tree(tree, label + "BlendTree");
            }
            Transitions(machine.Transitions); Transitions(machine.AnyStateTransitions); Transitions(machine.EntryTransitions); Transitions(machine.StateMachineTransitions);
            for (int i = 0; i < machine.StateMachines.Count; i++) Walk(machine.StateMachines[i], path + "/" + machine.StateMachines[i].Name);
            void Transitions(List<AnimatorController.Transition> list)
            {
                for (int i = 0; i < list.Count; i++)
                    for (int j = 0; j < list[i].Conditions.Count; j++)
                    { var condition = list[i].Conditions[j]; Add(condition.ParamName, "Transition '" + path + "/" + list[i].Name + "' condition", controller, v => condition.ParamName = v); }
            }
        }
        void Tree(BlendTree tree, string path)
        {
            if (!trees.Add(tree)) return;
            Add(tree.ParameterName, path + " X", tree, v => tree.ParameterName = v);
            Add(tree.ParameterNameY, path + " Y", tree, v => tree.ParameterNameY = v);
            for (int i = 0; i < tree.Children.Count; i++)
            {
                var child = tree.Children[i]; Add(child.DirectParameterName, path + " Direct", tree, v => child.DirectParameterName = v);
                if (child.Tree.Res is { } nested) Tree(nested, path + "/" + nested.Name);
            }
        }
    }
}
