// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private bool _autoLiveLink = true;
    private string? _pendingMakeTransitionFrom;
    private Animator? _liveAnimator;
    private GraphNode? _liveHexNode;
    private GraphNodeFace? _liveHexOriginalFace;
    internal AnimatorGraphPlaybackSnapshot LiveGraphSnapshot { get; private set; }
    public bool FollowTransitions { get; set; } = true;

    public bool AutoLiveLink
    {
        get => _autoLiveLink;
        set => _autoLiveLink = value;
    }

    public void NavigateToStateMachinePath(IReadOnlyList<string> path)
    {
        if (PathsEqual(_smPath, path)) return;
        RetireNavigation(); ClearGraphNavigationSelection();
        _smPath.Clear();
        for (int i = 0; i < path.Count; i++)
            _smPath.Add(path[i]);
        _graphDirty = true;
    }

    public AnimatorController.State? CreateStateFromClip(AnimationClip clip, Float2 graphPos)
    {
        if (_controller == null || clip == null) return null;
        Undo.Snapshot(_controller);
        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);
        string baseName = string.IsNullOrEmpty(clip.Name) ? "New State" : clip.Name;
        string name = AnimatorControllerEditGraph.UniqueStateName(_controller, _selectedLayerIndex, baseName, _smPath);
        var state = new AnimatorController.State
        {
            Name = name,
            Speed = 1f,
            IsLooping = true,
            PosX = graphPos.X,
            PosY = graphPos.Y,
            Motion = new AssetRef<AnimationClip>(clip),
        };
        states.Add(state);
        if (string.IsNullOrEmpty(AnimatorControllerEditGraph.GetDefaultStateName(_controller, _selectedLayerIndex, _smPath)))
            AnimatorControllerEditGraph.SetDefaultStateName(_controller, _selectedLayerIndex, name, _smPath);
        _graphDirty = true;
        return state;
    }

    public void CreateBlendTreeInState(string name)
    {
        if (_controller == null) return;
        var state = FindStateByName(name);
        if (state == null || BlendTreeEditorModel.HasTree(state)) return;
        Undo.Snapshot(_controller);
        string param = _controller.Parameters.Count > 0 ? _controller.Parameters[0].Name : string.Empty;
        BlendTreeEditorModel.AttachInline(state, BlendTreeEditorModel.CreateInline(state.Name, param));
        _graphDirty = true;
    }

    public void BeginMakeTransition(string fromStateName) => _pendingMakeTransitionFrom = fromStateName;

    public IReadOnlyList<string> CollectParameterRefs(string parameterName)
    {
        var refs = new List<string>();
        if (_controller == null || string.IsNullOrEmpty(parameterName)) return refs;
        var references = AnimatorParameterEditing.References(_controller, parameterName);
        for (int i = 0; i < references.Count; i++) refs.Add(references[i].Label);
        return refs;
    }

    internal void ApplyLiveLink()
    {
        _activeStateName = null;
        ClearLiveLinkVisuals();
        if (!Application.IsPlaying || _controller == null)
            return;

        Animator? animator = ResolveLiveAnimator();
        AnimatorControllerRuntime? runtime = animator?.GetLayerRuntime(_selectedLayerIndex);
        if (runtime == null) return;
        var snapshot = runtime.GetGraphPlaybackSnapshot();
        if (!AnimatorGraphLiveLink.TryBind(_controller, _selectedLayerIndex, runtime.Constant, snapshot.Current, out var current)) return;
        bool hasNext = AnimatorGraphLiveLink.TryBind(_controller, _selectedLayerIndex, runtime.Constant, snapshot.Next, out var next);
        LiveGraphSnapshot = snapshot;
        _activeStateName = current.State.Name;
        bool any = (snapshot.TransitionKind & AnimatorGraphTransitionKind.AnyState) != 0;
        if (_autoLiveLink)
        {
            var focus = hasNext && (snapshot.TransitionNormalizedTime > .5f || any) ? next : current;
            NavigateToLivePath(focus.Source.MachinePath.Span);
            // Navigation changes both node identities and wires. Paint only the new graph.
            RebuildGraphIfNeeded();
        }
        GraphNode? src = VisibleLiveNode(current), dst = hasNext ? VisibleLiveNode(next) : null;
        if (_autoLiveLink && FollowTransitions && _editingBlendTreeState == null && src != null)
        {
            float t = snapshot.HasTransitionClock ? Math.Clamp(snapshot.TransitionNormalizedTime, 0, 1) : 0f;
            Float2 position = dst == null ? src.Position : src.Position + (dst.Position - src.Position) * t;
            _ctrl.EnsureVisibleRect(position, new Float2(src.Width, src.Face?.Height ?? 39));
        }
        PaintLiveState(current);
        if (hasNext && !ReferenceEquals(current.State, next.State)) PaintLiveState(next);
        if (src?.Face is AnimatorGraphNodeFace { Hex: true })
        {
            // A child containing current is blue. Up is blue only for current in its parent
            // subtree, outside the active subtree; next never paints a blue hex.
            var path = current.Source.MachinePath.Span;
            bool blue = src.Id != UpNodeId || _smPath.Count > 0 && path.Length >= _smPath.Count - 1;
            for (int i = 0; blue && src.Id == UpNodeId && i < _smPath.Count - 1; i++)
                blue = path[i] == _smPath[i];
            if (blue)
            {
                _liveHexNode = src; _liveHexOriginalFace = src.Face;
                src.Face = AnimatorGraphNodeFace.Machine(false, active: true);
            }
        }
        if (!hasNext || !snapshot.HasTransitionClock || snapshot.TransitionIndex < 0) return;
        var edgeSource = current;
        // An interruption can be selected from the old outgoing state's transition list
        // while its physical blend is fading from the former incoming state.
        if ((uint)snapshot.TransitionOwnerStateIndex < (uint)runtime.Constant.States.Length)
        {
            int owner = snapshot.TransitionOwnerStateIndex;
            var sample = new AnimatorGraphStateSnapshot(true, owner, runtime.Constant.States[owner].NameHash,
                false, 0f, AnimatorGraphClockStatus.MissingMotion);
            if (AnimatorGraphLiveLink.TryBind(_controller, _selectedLayerIndex, runtime.Constant, sample, out var authored))
            { src = VisibleLiveNode(authored); edgeSource = authored; }
            else return;
        }
        bool exact = false;
        for (int i = 0; i < _wires.Count; i++)
            if (_wires[i].FromNode == src?.Id && _wires[i].ToNode == dst?.Id) { exact = true; break; }
        bool sameOwner = AnimatorGraphLiveLink.SamePath(edgeSource.Source.MachinePath.Span, next.Source.MachinePath.Span);
        float progress = AnimatorGraphLiveLink.EdgeFraction(snapshot.TransitionNormalizedTime, _autoLiveLink, sameOwner, any);
        bool activeIsNext = next.Source.MachinePath.Length == _smPath.Count
            && AnimatorGraphLiveLink.IsPrefix(_smPath, next.Source.MachinePath.Span);
        for (int i = 0; i < _wires.Count; i++)
        {
            var w = _wires[i];
            if (w.Face is AnimatorGraphEdgeFace face && AnimatorGraphLiveLink.HighlightEdge(
                w.FromNode == src?.Id, w.ToNode == dst?.Id, exact,
                w.FromNode == EntryNodeId, w.ToNode == EntryNodeId, w.FromNode == AnyStateNodeId,
                w.ToNode == ExitNodeId, activeIsNext, snapshot.TransitionKind)) face.LiveProgress = progress;
        }
    }

    private void NavigateToLivePath(ReadOnlySpan<string> path)
    {
        bool same = path.Length == _smPath.Count && AnimatorGraphLiveLink.IsPrefix(_smPath, path);
        if (same) return;
        RetireNavigation(); ClearGraphNavigationSelection(); _smPath.Clear();
        for (int i = 0; i < path.Length; i++) _smPath.Add(path[i]);
        _graphDirty = true;
    }

    private GraphNode? VisibleLiveNode(AnimatorGraphLiveLink.BoundState bound)
    {
        var path = bound.Source.MachinePath.Span;
        bool inside = AnimatorGraphLiveLink.IsPrefix(_smPath, path);
        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            if (!inside) { if (node.Id == UpNodeId) return node; }
            else if (path.Length == _smPath.Count) { if (node.Id == bound.State.Name) return node; }
            else if (node.Id.StartsWith(StateMachinePrefix, StringComparison.Ordinal)
                && node.UserData is string name && name == path[_smPath.Count]) return node;
        }
        return null;
    }

    private void PaintLiveState(AnimatorGraphLiveLink.BoundState bound)
    {
        if (bound.Source.MachinePath.Length != _smPath.Count
            || !AnimatorGraphLiveLink.IsPrefix(_smPath, bound.Source.MachinePath.Span)) return;
        var node = VisibleLiveNode(bound);
        if (node != null && bound.Snapshot.HasClock)
            node.Progress = AnimatorGraphLiveLink.Fraction(bound.Snapshot.NormalizedTime, bound.Snapshot.Loop);
    }

    internal void ClearLiveLinkVisuals()
    {
        LiveGraphSnapshot = default;
        _ctrl.CancelEnsureVisibleRect();
        if (_liveHexNode != null) _liveHexNode.Face = _liveHexOriginalFace;
        _liveHexNode = null; _liveHexOriginalFace = null;
        for (int i = 0; i < _wires.Count; i++)
            if (_wires[i].Face is AnimatorGraphEdgeFace face) face.LiveProgress = -1f;
        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            node.Progress = -1f;
            if (IsSpecialNode(node.Id)) continue;
            var state = FindStateByName(node.Id);
            if (state == null) continue;
            node.Accent = ReferenceEquals(state, _graphDefaultState) ? DefaultAccent : StateAccent;
            node.Face = AnimatorGraphNodeFace.State(ReferenceEquals(state, _graphDefaultState));
        }
    }

    internal Animator? ResolveLiveAnimator()
    {
        if (!Application.IsPlaying || _controller == null) { _liveAnimator = null; return null; }
        if (Selection.ActiveObject is GameObject go)
        {
            Animator? selected = go.GetComponent<Animator>();
            if (ValidLiveAnimator(selected))
                return _liveAnimator = selected;
        }
        if (ValidLiveAnimator(_liveAnimator)) return _liveAnimator;
        _liveAnimator = null;
        Scene? scene = Scene.Current;
        if (scene == null) return null;
        Animator?[] found = scene.FindObjectsOfType<Animator>();
        for (int i = 0; i < found.Length; i++)
        {
            Animator? candidate = found[i];
            if (ValidLiveAnimator(candidate))
                return _liveAnimator = candidate;
        }
        return null;
    }

    private bool ValidLiveAnimator(Animator? candidate)
        => Scene.Current != null && candidate is { IsDisposed: false, Enabled: true }
            && candidate.GameObject is { IsDisposed: false, EnabledInHierarchy: true } owner && owner.Scene == Scene.Current
            && _controller is { IsDisposed: false } && SameController(candidate);

    internal void HandleExternalDrop(Float2 graphPos)
    {
        if (_controller == null) return;
        if (DragDrop.Payload is not AssetDragPayload payload) return;
        var clips = new List<AnimationClip>();
        CollectDroppedClips(payload, clips);
        if (clips.Count == 0) return;

        Float2 pos = graphPos;
        for (int i = 0; i < clips.Count; i++)
        {
            CreateStateFromClip(clips[i], pos);
            pos.X += 180f;
        }
    }

    internal void TryCompleteMakeTransition()
    {
        if (_pendingMakeTransitionFrom == null || _selectedStateName == null) return;
        if (_selectedStateName == _pendingMakeTransitionFrom || IsSpecialNode(_selectedStateName)) return;
        CreateTransition(_pendingMakeTransitionFrom, _selectedStateName);
        _pendingMakeTransitionFrom = null;
    }

    internal void ConfirmDelete(string message, Action onYes)
        => Origami.Confirm("Delete", message, onYes);

    internal void ConfirmDeleteParameter()
    {
        if (_controller == null || _parameterPaper == null || _selectedParamIndex < 0 || _selectedParamIndex >= _controller.Parameters.Count) return;
        ConfirmDeleteParameter(new ParameterTarget(this, _parameterPaper, _selectedParamIndex));
    }

    internal void CreateStateFromSelectedClip(Float2 graphPos)
    {
        var selected = Selection.Selected;
        Float2 pos = graphPos;
        bool any = false;
        for (int i = 0; i < selected.Count; i++)
        {
            if (selected[i] is not ContentItem ci || ci.IsFolder) continue;
            if (!ci.RelativePath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)
                && !ci.Name.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                continue;
            if (AssetDatabase.Get(ci.Guid) is not AnimationClip clip) continue;
            CreateStateFromClip(clip, pos);
            pos.X += 180f;
            any = true;
        }
        if (!any && Selection.ActiveObject is ContentItem active
            && AssetDatabase.Get(active.Guid) is AnimationClip one)
        {
            CreateStateFromClip(one, graphPos);
        }
    }

    private bool SameController(Animator animator)
    {
        AnimatorController? res = animator.Controller.Res;
        if (res == _controller) return true;
        Guid id = animator.Controller.AssetID;
        return _controller != null && id != Guid.Empty && id == _controller.AssetID;
    }

    private static void CollectDroppedClips(AssetDragPayload payload, List<AnimationClip> clips)
    {
        Guid[] guids = payload.AssetGuids is { Length: > 0 } ? payload.AssetGuids : [payload.AssetGuid];
        string[] paths = payload.AssetPaths ?? Array.Empty<string>();
        for (int i = 0; i < guids.Length; i++)
        {
            bool looksLikeClip = payload.AssetType == typeof(AnimationClip);
            if (!looksLikeClip && i < paths.Length)
                looksLikeClip = paths[i].EndsWith(".anim", StringComparison.OrdinalIgnoreCase);
            if (!looksLikeClip && !string.IsNullOrEmpty(payload.AssetName))
                looksLikeClip = payload.AssetName.EndsWith(".anim", StringComparison.OrdinalIgnoreCase);
            if (!looksLikeClip) continue;
            if (AssetDatabase.Get(guids[i]) is AnimationClip clip)
                clips.Add(clip);
        }
    }

    private static bool PathsEqual(List<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

}
