using XEngine.Animation;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Display-only adaptation of Unity's root default-state object identity to XEngine's
/// name-based format. Ambiguous nested names have no default face; assets are never migrated.</summary>
internal static class AnimatorGraphDefaultAppearance
{
    internal static AnimatorController.State? Resolve(AnimatorController.StateMachine root)
    {
        string name = root.DefaultStateName;
        if (string.IsNullOrEmpty(name)) return null;
        for (int i = 0; i < root.States.Count; i++)
            if (root.States[i].Name == name) return root.States[i];
        for (int i = 0; i < root.StateMachines.Count; i++)
            if (root.StateMachines[i].Name == name) return Resolve(root.StateMachines[i]);
        AnimatorController.State? match = null;
        int matches = 0;
        Find(root, name, ref match, ref matches);
        return matches == 1 ? match : null;
    }

    private static void Find(AnimatorController.StateMachine machine, string name, ref AnimatorController.State? match, ref int count)
    {
        for (int i = 0; i < machine.States.Count; i++)
            if (machine.States[i].Name == name) { match = machine.States[i]; count++; }
        for (int i = 0; i < machine.StateMachines.Count; i++) Find(machine.StateMachines[i], name, ref match, ref count);
    }

    internal static bool Contains(AnimatorController.StateMachine machine, AnimatorController.State? state)
    {
        if (state == null) return false;
        for (int i = 0; i < machine.States.Count; i++) if (ReferenceEquals(machine.States[i], state)) return true;
        for (int i = 0; i < machine.StateMachines.Count; i++) if (Contains(machine.StateMachines[i], state)) return true;
        return false;
    }
}
