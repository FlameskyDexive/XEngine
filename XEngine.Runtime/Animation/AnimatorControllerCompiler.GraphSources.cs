using System;
using System.Collections.Generic;

namespace XEngine.Animation;

public static partial class AnimatorControllerCompiler
{
    private static AnimatorGraphTransitionKind GraphRoute(string destination)
        => destination == AnimatorController.ExitStateName ? AnimatorGraphTransitionKind.Exit
         : destination == AnimatorController.EntryStateName ? AnimatorGraphTransitionKind.Entry
         : AnimatorGraphTransitionKind.None;

    private static AnimatorGraphTransitionKind GraphRoute(string destination, AnimatorController.StateMachine owner)
    {
        var route = GraphRoute(destination);
        for (int i = 0; i < owner.States.Count; i++)
            if (owner.States[i].Name == destination) return route;
        for (int i = 0; i < owner.StateMachines.Count; i++)
            if (owner.StateMachines[i].Name == destination) return route | AnimatorGraphTransitionKind.Entry;
        return route;
    }

    private static AnimatorGraphStateSource[] CompileGraphStateSources(
        AnimatorController author, AnimatorControllerConstant constant)
    {
        var result = new AnimatorGraphStateSource[constant.States.Length];
        for (int li = 0; li < constant.Layers.Length; li++)
        {
            int index = constant.Layers[li].StatesStart;
            AnimatorController.StateMachine? root = author.Layers.Count > 0 ? author.Layers[li].Root : null;
            if (root != null) CollectGraphStateSources(root, li, Array.Empty<string>(), result, ref index);
            else
            {
                var states = author.Layers.Count > 0 ? author.Layers[li].States : author.States;
                for (int si = 0; si < states.Count; si++)
                    result[index++] = new(li, states[si], si, Array.Empty<string>());
            }
        }
        return result;
    }

    private static void CollectGraphStateSources(AnimatorController.StateMachine machine, int layer,
        string[] path, AnimatorGraphStateSource[] result, ref int index)
    {
        for (int si = 0; si < machine.States.Count; si++)
            result[index++] = new(layer, machine.States[si], si, path);
        for (int mi = 0; mi < machine.StateMachines.Count; mi++)
        {
            var child = machine.StateMachines[mi];
            var childPath = new string[path.Length + 1];
            Array.Copy(path, childPath, path.Length); childPath[^1] = child.Name;
            CollectGraphStateSources(child, layer, childPath, result, ref index);
        }
    }
}
