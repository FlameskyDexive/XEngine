using System;
using System.Collections.Generic;
using XEngine.Animation;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Layer mutations shared by the compact list and its settings popup.</summary>
internal static class AnimatorLayerEditing
{
    internal static int ReorderDestination(AnimatorController controller, int from, int insertion)
    {
        int count = controller.Layers.Count;
        if (from < 0 || from >= count || insertion < 0 || insertion > count) return -1;
        int destination = insertion > from ? insertion - 1 : insertion;
        return destination == from ? -1 : destination;
    }

    // Preserve every valid source by old index identity, including forward references.
    // Moving index zero intentionally changes which layer provides the base pose.
    internal static bool Reorder(AnimatorController controller, int from, int insertion)
    {
        int destination = ReorderDestination(controller, from, insertion);
        if (destination < 0) return false;
        var layer = controller.Layers[from]; controller.Layers.RemoveAt(from); controller.Layers.Insert(destination, layer);
        for (int i = 0; i < controller.Layers.Count; i++)
        {
            var current = controller.Layers[i]; int source = current.SyncedLayerIndex;
            if (source < 0 || source >= controller.Layers.Count) continue;
            if (source == from) current.SyncedLayerIndex = destination;
            else if (from < destination && source > from && source <= destination) current.SyncedLayerIndex = source - 1;
            else if (destination < from && source >= destination && source < from) current.SyncedLayerIndex = source + 1;
        }
        return true;
    }

    internal static string Rename(AnimatorController controller, int index, string? value)
    {
        string current = AnimatorControllerEditGraph.LayerName(controller, index);
        string requested = value?.Trim() ?? "";
        if (requested.Length == 0) return current;
        string unique = requested;
        for (int suffix = 1; Exists(unique); suffix++) unique = requested + " " + suffix;
        if (current != unique) AnimatorControllerEditGraph.MutableLayer(controller, index).Name = unique;
        return unique;

        bool Exists(string name)
        {
            for (int i = 0; i < controller.Layers.Count; i++)
                if (i != index && string.Equals(controller.Layers[i].Name, name, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    internal static int[] SyncSources(AnimatorController controller, int index)
    {
        var result = new List<int>();
        int count = AnimatorControllerEditGraph.EffectiveLayerCount(controller);
        for (int i = 0; i < count; i++)
            if (i != index && (controller.Layers.Count == 0 || controller.Layers[i].SyncedLayerIndex < 0)) result.Add(i);
        return result.ToArray();
    }

    internal static float DisplayWeight(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    internal static bool IsSyncSource(AnimatorController controller, int target, int source, AnimatorController.Layer expected)
        => source >= 0 && source < controller.Layers.Count && source != target
            && ReferenceEquals(controller.Layers[source], expected) && expected.SyncedLayerIndex < 0;
}
