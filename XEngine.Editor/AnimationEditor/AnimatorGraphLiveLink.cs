using System;
using System.Collections.Generic;
using XEngine.Animation;

namespace XEngine.Editor.AnimationEditor;

internal static class AnimatorGraphLiveLink
{
    internal readonly record struct BoundState(AnimatorController.State State, AnimatorGraphStateSource Source,
        AnimatorGraphStateSnapshot Snapshot);

    internal static bool TryBind(AnimatorController controller, int layer, AnimatorControllerConstant constant,
        AnimatorGraphStateSnapshot sample, out BoundState bound)
    {
        bound = default;
        if (!sample.Valid || (uint)sample.StateIndex >= (uint)constant.GraphStateSources.Length) return false;
        var source = constant.GraphStateSources[sample.StateIndex];
        if (source.LayerIndex != layer) return false;
        // The override window edits overrides, not its base's graph. Do not navigate a base
        // path through the empty override authoring shell.
        if (controller is AnimatorOverrideController) return false;
        if (layer < 0 || layer >= Math.Max(1, controller.Layers.Count)) return false;
        var root = controller.Layers.Count > 0 ? controller.Layers[layer].Root : null;
        var states = root?.States ?? (controller.Layers.Count > 0 ? controller.Layers[layer].States : controller.States);
        var path = source.MachinePath.Span;
        for (int i = 0; i < path.Length; i++)
        {
            if (root == null) return false;
            AnimatorController.StateMachine? child = null;
            for (int j = 0; j < root.StateMachines.Count; j++)
                if (root.StateMachines[j].Name == path[i]) { child = root.StateMachines[j]; break; }
            if (child == null) return false;
            root = child; states = child.States;
        }
        if ((uint)source.StateOrdinal >= (uint)states.Count) return false;
        var state = states[source.StateOrdinal];
        // Authoring edits can outlive a compiled constant; reject a displaced binding.
        if (!ReferenceEquals(state, source.AuthoredState) || state.Name != source.StateName
            || AnimationNameHash.Hash(state.Name) != sample.NameHash) return false;
        bound = new(state, source, sample); return true;
    }

    internal static float Fraction(float normalizedTime, bool loop)
    {
        if (!float.IsFinite(normalizedTime)) return -1f;
        if (!loop) return Math.Clamp(normalizedTime, 0f, 1f);
        return normalizedTime < 0f ? 1f - MathF.Abs(normalizedTime) % 1f : normalizedTime % 1f;
    }

    internal static bool SamePath(ReadOnlySpan<string> a, ReadOnlySpan<string> b)
        => a.SequenceEqual(b);
    internal static bool IsPrefix(IReadOnlyList<string> prefix, ReadOnlySpan<string> path)
    {
        if (prefix.Count > path.Length) return false;
        for (int i = 0; i < prefix.Count; i++) if (prefix[i] != path[i]) return false;
        return true;
    }

    internal static bool HighlightEdge(bool sourceMatches, bool destinationMatches, bool exactExists,
        bool fromEntry, bool toEntry, bool fromAny, bool toExit, bool activeIsNext,
        AnimatorGraphTransitionKind kind)
    {
        bool any = (kind & AnimatorGraphTransitionKind.AnyState) != 0;
        bool entry = (kind & AnimatorGraphTransitionKind.Entry) != 0;
        bool exit = (kind & AnimatorGraphTransitionKind.Exit) != 0;
        if (any && entry) return activeIsNext ? destinationMatches && fromEntry || toEntry && fromAny : destinationMatches && fromAny;
        if (any) return destinationMatches && fromAny;
        if (sourceMatches && destinationMatches) return true;
        if (exit) return sourceMatches && toExit || !exactExists && destinationMatches && fromEntry || !exactExists && sourceMatches && toEntry;
        return entry && (destinationMatches && fromEntry || sourceMatches && toEntry);
    }

    internal static float EdgeFraction(float time, bool autoNavigate, bool sameOwner, bool anyState)
        => float.IsFinite(time) ? Math.Clamp(autoNavigate && !sameOwner && !anyState ? time % .5f / .5f : time, 0f, 1f) : -1f;
}
