using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Animation;

/// <summary>Per-activation authored dependency snapshot. A cache miss is unresolved, not proof
/// that an asset is permanently missing. No snapshot is retained globally or reused across edits.</summary>
internal sealed class AnimatorMotionResources
{
    internal enum Resolution { Default, Blocking, Request, Inventory }
    internal readonly List<AssetRef<AnimationClip>> Clips = new();
    private readonly List<AssetRef<BlendTree>> _trees = new();
    private readonly List<AssetRef<AnimatorController>> _controllers = new();
    private readonly List<AssetRef<AvatarMask>> _masks = new();
    private readonly List<AssetRef<XEngine.Animation.Humanoid.Avatar>> _avatars = new();
    private readonly HashSet<EngineObject> _active = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<EngineObject> _visited = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<AnimatorController.StateMachine> _machines = new(ReferenceEqualityComparer.Instance);
    private readonly Resolution _resolution;
    internal bool Complete { get; private set; } = true;
    internal bool InvalidGraph { get; private set; }
    internal int UnresolvedCount { get; private set; }
    internal AnimatorController? ResolvedAuthor { get; private set; }

    private AnimatorMotionResources(Resolution resolution) => _resolution = resolution;

    internal static bool HasTree(AnimatorController.State state)
        => state.BlendTree is { IsExplicitNull: false };

    internal static AssetRef<AnimationClip> SelectedClip(AnimatorController.State state)
        => !state.Motion.IsExplicitNull ? state.Motion : state.Motions.Count > 0 ? state.Motions[0] : default;

    internal static IAssetRef? SelectedMotion(AnimatorController.State state)
    {
        if (HasTree(state)) return state.BlendTree!.Value;
        var clip = SelectedClip(state);
        if (!clip.IsExplicitNull) return clip;
        return null;
    }

    internal static AnimatorMotionResources Collect(AnimatorController author, Resolution resolution)
    {
        var result = new AnimatorMotionResources(resolution);
        result.Controller(author);
        return result;
    }

    private T? Resolve<T>(AssetRef<T> reference) where T : EngineObject
    {
        if (reference.IsExplicitNull) return null;
        T? asset;
        if (_resolution == Resolution.Blocking) { reference.EnsureLoaded(); asset = reference.ResWeak; }
        else if (_resolution is Resolution.Default or Resolution.Inventory) asset = reference.Res;
        else
        {
            asset = reference.ResWeak ?? AssetDatabase.GetCached(reference.AssetID) as T;
            if (asset == null && reference.AssetID != Guid.Empty) AssetLoader.Request(reference.AssetID);
        }
        if (asset == null || asset.IsDisposed) { Complete = false; UnresolvedCount++; return null; }
        return asset;
    }

    private bool Enter(EngineObject asset)
    {
        if (_active.Contains(asset)) { InvalidGraph = true; Complete = false; return false; }
        // Inventory preserves repeated authored occurrences; activation visits a shared DAG once.
        if (_resolution != Resolution.Inventory && !_visited.Add(asset)) return false;
        _active.Add(asset);
        return true;
    }

    private void Controller(AnimatorController author)
    {
        if (author.IsDisposed) { Complete = false; return; }
        if (!Enter(author)) return;
        _controllers.Add(new(author));
        if (author is not AnimatorOverrideController { Base.IsExplicitNull: false }) ResolvedAuthor = author;
        if (author is AnimatorOverrideController ov && !ov.Base.IsExplicitNull)
        {
            _controllers.Add(ov.Base);
            if (Resolve(ov.Base) is { } parent) Controller(parent);
            // Preserve the existing overlay inventory contract: all explicit destinations
            // must resolve before activation, including currently unused override entries.
            for (int i = 0; i < ov.Overrides.Count; i++) Clip(ov.Overrides[i].To);
        }
        else if (author.Layers.Count == 0) States(author.States);
        else
            for (int i = 0; i < author.Layers.Count; i++)
            {
                var layer = author.Layers[i];
                if (_resolution != Resolution.Inventory && !layer.Mask.IsExplicitNull) { _masks.Add(layer.Mask); Resolve(layer.Mask); }
                if (layer.Root != null) Machine(layer.Root); else States(layer.States);
            }
        if (_resolution == Resolution.Inventory && author is AnimatorOverrideController { Base.IsExplicitNull: true } emptyOverlay)
            for (int i = 0; i < emptyOverlay.Overrides.Count; i++) Clip(emptyOverlay.Overrides[i].To);
        _active.Remove(author);
    }

    private void Machine(AnimatorController.StateMachine machine)
    {
        if (!_machines.Add(machine)) { InvalidGraph = true; Complete = false; return; }
        States(machine.States);
        for (int i = 0; i < machine.StateMachines.Count; i++) Machine(machine.StateMachines[i]);
        _machines.Remove(machine);
    }

    private void States(List<AnimatorController.State> states)
    {
        for (int i = 0; i < states.Count; i++)
        {
            var state = states[i];
            if (HasTree(state)) Tree(state.BlendTree!.Value);
            else if (_resolution == Resolution.Inventory)
            {
                // Public GetClipReferences also serves batch extraction: keep the entire
                // legacy motion inventory, including empty slots and repeated occurrences.
                Clip(state.Motion);
                for (int j = 0; j < state.Motions.Count; j++) Clip(state.Motions[j]);
            }
            else Clip(SelectedClip(state));
        }
    }

    private void Clip(AssetRef<AnimationClip> reference)
    {
        if (reference.IsExplicitNull)
        { if (_resolution == Resolution.Inventory) Clips.Add(reference); return; }
        Clips.Add(reference);
        if (_resolution == Resolution.Inventory)
        {
            if (reference.ResWeak == null && AssetDatabase.GetCached(reference.AssetID) is not AnimationClip)
            { Complete = false; UnresolvedCount++; }
            return;
        }
        Resolve(reference);
    }

    private void Tree(AssetRef<BlendTree> reference)
    {
        _trees.Add(reference);
        var tree = Resolve(reference);
        if (tree == null || !Enter(tree)) return;
        for (int i = 0; i < tree.Children.Count; i++)
        {
            var child = tree.Children[i];
            if (_resolution == Resolution.Inventory)
            {
                Clip(child.Clip);
                if (!child.Tree.IsExplicitNull) Tree(child.Tree);
            }
            else if (!child.Tree.IsExplicitNull) Tree(child.Tree); else Clip(child.Clip);
        }
        _active.Remove(tree);
    }

    internal void LockToScene(Scene? scene)
    {
        if (scene == null) return;
        for (int i = 0; i < Clips.Count; i++) Clips[i].LockToScene(scene);
        for (int i = 0; i < _trees.Count; i++) _trees[i].LockToScene(scene);
        for (int i = 0; i < _controllers.Count; i++) _controllers[i].LockToScene(scene);
        for (int i = 0; i < _masks.Count; i++) _masks[i].LockToScene(scene);
        for (int i = 0; i < _avatars.Count; i++) _avatars[i].LockToScene(scene);
    }

    internal void IncludeAvatar(AssetRef<XEngine.Animation.Humanoid.Avatar> avatar)
    {
        if (avatar.IsExplicitNull) return;
        _avatars.Add(avatar);
        Resolve(avatar);
    }
}
