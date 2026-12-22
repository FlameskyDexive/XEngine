using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private AnimatorController.State? _behaviourPickerState;
    private AnimatorController? _behaviourPickerController;
    private long _stateBindingEpoch;
    private string? _transitionListSelectionState;
    private string? _transitionListSelectionAnchor;
    private readonly List<string> _transitionListSelection = new();
    private readonly TransitionListGeometry _transitionListGeometry = new();

    // The state header thumbnail: the state-machine glyph of the animation type icons, in the
    // cyan accent family of AssetTypeStyles (IP-A3.5).
    private static readonly Color StateHeaderAccent = Color.FromArgb(255, 52, 211, 238);
    private static readonly IOrigamiIcon StateHeaderIcon =
        EditorVectorIcon.TryLoad("Types.StateMachine", StateHeaderAccent) ?? EditorIcons.Film_I;

    public IReadOnlyList<string> SelectedTransitionListNames => _transitionListSelection;

    private sealed class TransitionListIdentity
    {
        internal readonly StateInspectorTarget Target;
        internal readonly AnimatorController.State State;
        private readonly List<string> _names;
        private readonly string[] _nameSnapshot;
        private readonly AnimatorController.Transition?[] _transitions;

        internal TransitionListIdentity(StateInspectorTarget target)
        {
            Target = target;
            State = target.State;
            _names = State.TransitionNames;
            _nameSnapshot = _names.ToArray();
            _transitions = new AnimatorController.Transition?[_nameSnapshot.Length];
            for (int i = 0; i < _nameSnapshot.Length; i++)
                _transitions[i] = target.Owner.FindTransition(_nameSnapshot[i]);
        }

        internal int Count => _nameSnapshot.Length;
        internal string NameAt(int index) => _nameSnapshot[index];

        internal bool IsCurrent
        {
            get
            {
                if (!Target.IsCurrent || !ReferenceEquals(State.TransitionNames, _names) || _names.Count != _nameSnapshot.Length)
                    return false;
                for (int i = 0; i < _nameSnapshot.Length; i++)
                    if (_names[i] != _nameSnapshot[i] || !ReferenceEquals(Target.Owner.FindTransition(_nameSnapshot[i]), _transitions[i]))
                        return false;
                return true;
            }
        }

        internal bool Contains(string name)
        {
            for (int i = 0; i < _nameSnapshot.Length; i++)
                if (_nameSnapshot[i] == name && _transitions[i] != null) return true;
            return false;
        }
    }

    private sealed class TransitionListReorderPayload : DragPayload
    {
        internal readonly AnimatorWindow Owner;
        internal readonly TransitionListIdentity Identity;
        internal readonly string TransitionName;
        public override string DisplayName => TransitionName;

        internal TransitionListReorderPayload(AnimatorWindow owner, TransitionListIdentity identity, string transitionName)
        {
            Owner = owner;
            Identity = identity;
            TransitionName = transitionName;
        }

        internal bool IsCurrent => ReferenceEquals(Owner, Identity.Target.Owner)
            && Owner.CanReorderStateTransitions && Identity.IsCurrent && Identity.Contains(TransitionName);
    }

    private sealed class TransitionListGeometry
    {
        private float[] _tops = Array.Empty<float>();
        private float[] _bottoms = Array.Empty<float>();
        private bool[] _laidOut = Array.Empty<bool>();
        internal float X, Y, Width, Height;
        internal int Count { get; private set; }

        internal void Reset(int count)
        {
            Count = count;
            if (_tops.Length < count)
            {
                _tops = new float[count];
                _bottoms = new float[count];
                _laidOut = new bool[count];
            }
            Array.Clear(_laidOut, 0, count);
            X = Y = Width = Height = 0;
        }

        internal void Set(int index, float x, float y, float width, float height)
        {
            if ((uint)index >= (uint)Count) return;
            _tops[index] = y;
            _bottoms[index] = y + height;
            _laidOut[index] = true;
            if (index == 0) { X = x; Y = y; Width = width; }
            if (!_laidOut[0]) return;
            float bottom = Y;
            for (int i = 0; i < Count; i++)
                if (_laidOut[i]) bottom = Math.Max(bottom, _bottoms[i]);
            Height = bottom - Y;
        }

        internal bool TryInsertion(float x, float y, out int insertion)
        {
            insertion = 0;
            if (Count == 0 || Width <= 0 || Height <= 0 || x < X || x >= X + Math.Max(0, Width - 6)
                || y < Y || y >= Y + Height) return false;
            for (int i = 0; i < Count; i++)
            {
                if (!_laidOut[i]) return false;
                if (y < (_tops[i] + _bottoms[i]) * 0.5f) { insertion = i; return true; }
            }
            insertion = Count;
            return true;
        }

        internal float InsertionY(int insertion)
        {
            if (Count == 0) return Y;
            if (insertion <= 0) return _tops[0];
            if (insertion >= Count) return _bottoms[Count - 1];
            return (_tops[insertion - 1] + _bottoms[insertion]) * 0.5f;
        }
    }

    private sealed class StateInspectorTarget
    {
        internal readonly AnimatorController Controller;
        internal readonly AnimatorController.State State;
        private readonly AnimatorWindow _owner;
        internal AnimatorWindow Owner => _owner;
        private readonly Paper _paper;
        private readonly int _layerIndex, _navigation;
        private readonly long _revision;
        private readonly long _selectionVersion;
        private readonly long _bindingEpoch;
        private readonly Func<bool>? _presentationIsCurrent;
        private readonly float _dpi;
        private readonly bool _playing;
        private readonly object? _selection;
        private readonly AnimatorController.Layer? _layer;
        private readonly string[] _path;
        private readonly List<AnimatorController.State> _states;

        internal StateInspectorTarget(AnimatorWindow owner, Paper paper, AnimatorController.State state, Func<bool>? presentationIsCurrent)
        {
            _owner = owner; _paper = paper; Controller = owner._controller!; State = state;
            _layerIndex = owner._selectedLayerIndex; _navigation = owner._navigationEpoch;
            _revision = owner._inspectorRevision; _dpi = paper.DpiScale; _playing = XEngine.Runtime.Application.IsPlaying;
            _selection = Selection.ActiveObject; _path = owner._smPath.ToArray();
            _selectionVersion = Selection.ChangeVersion; _presentationIsCurrent = presentationIsCurrent;
            _bindingEpoch = owner._stateBindingEpoch;
            _layer = Controller.Layers.Count == 0 ? null : Controller.Layers[_layerIndex];
            _states = AnimatorControllerEditGraph.States(Controller, _layerIndex, _path);
        }

        internal bool IsCurrent
        {
            get
            {
                if (_owner._chromeClosed || _presentationIsCurrent?.Invoke() == false || Controller.IsDisposed || !ReferenceEquals(Controller, _owner._controller)
                    || _revision != _owner._inspectorRevision || _navigation != _owner._navigationEpoch || _bindingEpoch != _owner._stateBindingEpoch
                    || _layerIndex != _owner._selectedLayerIndex || _dpi != _paper.DpiScale
                    || _playing != XEngine.Runtime.Application.IsPlaying || _selectionVersion != Selection.ChangeVersion || !ReferenceEquals(_selection, Selection.ActiveObject)
                    || _owner._selectedStateNames.Count != 1 || _owner._selectedStateName != State.Name
                    || _owner._selectedTransitionName != null || _path.Length != _owner._smPath.Count) return false;
                for (int i = 0; i < _path.Length; i++) if (_path[i] != _owner._smPath[i]) return false;
                if (_layer == null ? Controller.Layers.Count != 0 : (uint)_layerIndex >= (uint)Controller.Layers.Count
                    || !ReferenceEquals(_layer, Controller.Layers[_layerIndex])) return false;
                try
                {
                    return ReferenceEquals(_states, AnimatorControllerEditGraph.States(Controller, _layerIndex, _path))
                        && _states.Contains(State) && ReferenceEquals(_owner.FindStateByName(State.Name), State);
                }
                catch (KeyNotFoundException) { return false; }
            }
        }

        internal void Change(Action action, bool allowModal = false)
        {
            if (!IsCurrent || !allowModal && Modal.IsOpen) return;
            Undo.Snapshot(Controller); action();
            _owner._graphDirty = true; _owner.BumpContent(); _owner.BumpVisual();
        }
    }

    private bool CanReorderStateTransitions => _controller is { IsDisposed: false }
        && !Application.IsPlaying && !Origami.IsReadOnly && !Modal.IsOpen && !ContextMenu.IsOpen;

    private void ResetTransitionListSelection()
    {
        _transitionListSelectionState = null;
        _transitionListSelectionAnchor = null;
        _transitionListSelection.Clear();
    }

    private void SelectTransitionListRow(TransitionListIdentity identity, string name, bool control, bool shift)
    {
        if (!identity.IsCurrent || Modal.IsOpen || !identity.Contains(name)) return;
        AnimatorController.State state = identity.State;
        if (!control && !shift)
        {
            _transitionListSelectionState = state.Name;
            _transitionListSelectionAnchor = name;
            _transitionListSelection.Clear();
            _transitionListSelection.Add(name);
            SelectTransitionByName(name);
            return;
        }

        if (_transitionListSelectionState != state.Name)
        {
            _transitionListSelectionState = state.Name;
            _transitionListSelectionAnchor = name;
            _transitionListSelection.Clear();
        }

        if (shift)
        {
            string anchor = _transitionListSelectionAnchor ?? name;
            int a = -1, b = -1;
            for (int i = 0; i < identity.Count; i++)
            {
                if (identity.NameAt(i) == anchor && a < 0) a = i;
                if (identity.NameAt(i) == name && b < 0) b = i;
            }
            if (a < 0 || b < 0) return;
            _transitionListSelection.Clear();
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++)
                if (identity.Contains(identity.NameAt(i))) _transitionListSelection.Add(identity.NameAt(i));
        }
        else
        {
            int selectedIndex = _transitionListSelection.IndexOf(name);
            if (selectedIndex >= 0) _transitionListSelection.RemoveAt(selectedIndex);
            else _transitionListSelection.Add(name);
            _transitionListSelectionAnchor = name;
        }

        ApplyTransitionListSelection(identity);
    }

    private void ApplyTransitionListSelection(TransitionListIdentity identity)
    {
        if (!identity.IsCurrent) return;
        _transitionListSelectionState = identity.State.Name;
        _selectedStateNames.Clear();
        _selectedStateNames.Add(identity.State.Name);
        _selectedStateName = identity.State.Name;
        _selectedTransitionNames.Clear();
        for (int i = 0; i < identity.Count; i++)
            if (_transitionListSelection.Contains(identity.NameAt(i)) && identity.Contains(identity.NameAt(i)))
                _selectedTransitionNames.Add(identity.NameAt(i));
        _selectedTransitionName = null;
        _pinTransitionInspector = false;
        QueueGraphTransitionSelection(_selectedTransitionNames);
        PublishGraphInspectorSelection();
    }

    private void OpenTransitionListSelection(TransitionListIdentity identity)
    {
        if (!identity.IsCurrent || Modal.IsOpen || _transitionListSelectionState != identity.State.Name) return;
        var selected = new List<string>();
        for (int i = 0; i < identity.Count; i++)
            if (_transitionListSelection.Contains(identity.NameAt(i)) && identity.Contains(identity.NameAt(i)))
                selected.Add(identity.NameAt(i));
        if (selected.Count == 0) return;
        _selectedTransitionNames.Clear();
        _selectedTransitionNames.AddRange(selected);
        _selectedTransitionName = selected[0];
        _selectedStateNames.Clear();
        _selectedStateName = null;
        _pinTransitionInspector = true;
        QueueGraphTransitionSelection(_selectedTransitionNames);
        PublishGraphInspectorSelection();
    }

    private void DeleteTransitionListSelection(TransitionListIdentity identity, IReadOnlyList<string> requested)
    {
        if (!identity.IsCurrent || Modal.IsOpen) return;
        var names = new List<string>();
        for (int i = 0; i < requested.Count; i++)
            if (identity.Contains(requested[i]) && !names.Contains(requested[i])) names.Add(requested[i]);
        if (names.Count == 0 || !DeleteTransitions(names)) return;
        ResetTransitionListSelection();
        SelectStateAfterTransitionListEdit(identity.State.Name);
    }

    private void SelectStateAfterTransitionListEdit(string stateName)
    {
        _selectedStateNames.Clear();
        if (FindStateByName(stateName) == null) { ClearGraphNavigationSelection(); return; }
        _selectedStateNames.Add(stateName);
        _selectedStateName = stateName;
        _selectedTransitionNames.Clear();
        _selectedTransitionName = null;
        _pinTransitionInspector = false;
        _graphDirty = true;
        _ctrl.SelectNodes(_selectedStateNames);
        _graphSelectionSyncPending = true;
        BumpContent();
        PublishGraphInspectorSelection();
    }

    private void FinishTransitionListReorder(Paper paper, Float2 pointer)
    {
        if (DragDrop.Payload is not TransitionListReorderPayload payload || !ReferenceEquals(payload.Owner, this)) return;
        TransitionListGeometry geometry = _transitionListGeometry;
        int insertion = -1;
        bool valid = payload.IsCurrent && paper.IsPointerReleased(PaperMouseBtn.Left)
            && geometry.TryInsertion((float)pointer.X, (float)pointer.Y, out insertion);
        DragDrop.EndDrag();
        if (!valid) return;

        var identity = payload.Identity;
        int from = -1;
        for (int i = 0; i < identity.Count; i++)
            if (identity.NameAt(i) == payload.TransitionName) { from = i; break; }
        int destination = insertion > from ? insertion - 1 : insertion;
        if (from < 0 || destination == from || !identity.IsCurrent || _controller == null) return;

        Undo.Snapshot(_controller);
        if (!MoveTransition(identity.State.Name, payload.TransitionName, destination - from)) return;
        _transitionListSelectionState = identity.State.Name;
        _transitionListSelectionAnchor = payload.TransitionName;
        _transitionListSelection.Clear();
        _transitionListSelection.Add(payload.TransitionName);
        _selectedStateNames.Clear();
        _selectedStateNames.Add(identity.State.Name);
        _selectedStateName = identity.State.Name;
        _selectedTransitionNames.Clear();
        _selectedTransitionNames.Add(payload.TransitionName);
        _selectedTransitionName = null;
        _pinTransitionInspector = false;
        _graphDirty = true;
        BumpContent();
        QueueGraphTransitionSelection(_selectedTransitionNames);
        PublishGraphInspectorSelection();
    }

    private void DrawTransitionListReorderFeedback(Paper paper)
    {
        if (DragDrop.Payload is not TransitionListReorderPayload payload || !ReferenceEquals(payload.Owner, this)) return;
        if (!payload.IsCurrent || DragDrop.IsDropFrame) { DragDrop.Cancel(); return; }
        if (!DragDrop.CanReceive(paper)) return;
        TransitionListGeometry geometry = _transitionListGeometry;
        if (!geometry.TryInsertion((float)paper.PointerPos.X, (float)paper.PointerPos.Y, out int insertion))
        {
            DragDrop.SetVisualMode(paper, DragVisualMode.Rejected);
            return;
        }
        DragDrop.SetVisualMode(paper, DragVisualMode.Move);
        float y = geometry.InsertionY(insertion);
        paper.Box("anim_ins_tr_insertion").PositionType(PositionType.SelfDirected)
            .Position(geometry.X, y).Size(Math.Max(0, geometry.Width - 6), 2)
            .BackgroundColor(EditorTheme.Purple400).IsNotInteractable();
    }

    private void DrawStateHeader(Paper paper, float width, StateInspectorTarget target)
    {
        var state = target.State;
        using (paper.Row("anim_state_header").Width(width).Height(50).Margin(0, 0, 6, 4)
            .Padding(6, 6, 6, 5).Clip().BackgroundColor(Color.FromArgb(62, 62, 62)).Enter())
        {
            paper.Box("state_thumbnail").Size(32, 32).IsNotInteractable()
                .Icon(paper, StateHeaderIcon, Color.White, size: 32);
            float content = Math.Max(0, width - 50);
            using (paper.Column("state_identity").Size(content, 39).Margin(6, 0, 0, 0).Padding(0, 0, 2, 0).Enter())
            {
                // The state overrides the generic title with a delayed 18px text field.
                // No help/settings actions are hosted here yet; reserve the title's final 4px.
                Origami.TextField(paper, "anim_ins_sn", state.Name, name => RenameInspectedState(target, name))
                    .Toolbar(18, 12).Width(Math.Max(0, content - 4)).Delayed().Show();
                paper.Box("identity_line_gap").Height(1).IsNotInteractable();
                using (paper.Row("state_tag").Size(content, 18).Clip().Enter())
                {
                    paper.Box("tag_label").Size(Math.Min(30, content), 18).IsNotInteractable()
                        .Text("Tag", EditorTheme.DefaultFont!).FontSize(12).TextColor(Color.FromArgb(196, 196, 196))
                        .Alignment(TextAlignment.MiddleLeft);
                    Origami.TextField(paper, "anim_ins_stgv", state.Tag, value =>
                    { if (value != state.Tag) target.Change(() => state.Tag = value); })
                        .Toolbar(18, 12).Width(Math.Max(0, content - 30)).Show();
                }
            }
        }
    }

    private void RenameInspectedState(StateInspectorTarget target, string name)
    {
        if (!target.IsCurrent || string.IsNullOrWhiteSpace(name) || IsSpecialNode(name) || name == target.State.Name) return;
        var states = AnimatorControllerEditGraph.States(target.Controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < states.Count; i++) if (!ReferenceEquals(states[i], target.State) && states[i].Name == name) return;
        var children = AnimatorControllerEditGraph.ChildMachines(target.Controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < children.Count; i++) if (children[i].Name == name) return;
        target.Change(() =>
        {
            string old = target.State.Name;
            var machine = AnimatorControllerEditGraph.Machine(target.Controller, _selectedLayerIndex, _smPath);
            RenameDestinations(machine.Transitions, old, name); RenameDestinations(machine.AnyStateTransitions, old, name);
            RenameDestinations(machine.EntryTransitions, old, name); RenameDestinations(machine.StateMachineTransitions, old, name);
            if (AnimatorControllerEditGraph.GetDefaultStateName(target.Controller, _selectedLayerIndex, _smPath) == old)
                AnimatorControllerEditGraph.SetDefaultStateName(target.Controller, _selectedLayerIndex, name, _smPath);
            target.State.Name = name;
            SelectStates(name);
        });
    }

    private static void RenameDestinations(List<AnimatorController.Transition> transitions, string old, string name)
    {
        for (int i = 0; i < transitions.Count; i++)
            if (transitions[i].DestinationStateName == old) transitions[i].DestinationStateName = name;
    }

    private static bool BehaviourListMatches(AnimatorController.State state, StateMachineBehaviourSlot[] snapshot)
    {
        if (snapshot.Length != state.Behaviours.Count) return false;
        for (int i = 0; i < snapshot.Length; i++)
            if (!ReferenceEquals(snapshot[i], state.Behaviours[i]) || snapshot[i].Id != state.Behaviours[i].Id)
                return false;
        return true;
    }
}
