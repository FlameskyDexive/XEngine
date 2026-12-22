using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private long _transitionBindingEpoch;

    /// <summary>Identity and lifetime guard for one rendered transition Inspector.</summary>
    private sealed class TransitionInspectorTarget
    {
        internal readonly AnimatorController Controller;
        internal readonly AnimatorController.Transition Transition;

        private readonly AnimatorWindow _owner;
        private readonly Paper _paper;
        private readonly Func<bool>? _presentationIsCurrent;
        private readonly int _layerIndex;
        private readonly int _navigationEpoch;
        private readonly long _inspectorRevision;
        private readonly long _bindingEpoch;
        private readonly long _selectionVersion;
        private readonly float _dpi;
        private readonly bool _playing;
        private readonly object? _selection;
        private readonly int _selectedCount;
        private readonly string? _singleSelectedName;
        private readonly string[]? _selectedNames;
        private readonly string? _selectedName;
        private readonly string _transitionName;
        private readonly List<AnimatorController.Transition>? _transitionList;
        private readonly List<AnimatorController.Parameter> _parameterList;
        private readonly int _transitionIndex;
        private readonly List<AnimatorController.Condition> _conditions;
        private ParameterSnapshot[]? _parameters;
        private string[]? _parameterNames;

        internal TransitionInspectorTarget(
            AnimatorWindow owner,
            Paper paper,
            string transitionName,
            AnimatorController.Transition transition,
            Func<bool>? presentationIsCurrent,
            string[]? selectedNamesSnapshot = null)
        {
            _owner = owner;
            _paper = paper;
            Controller = owner._controller!;
            Transition = transition;
            _presentationIsCurrent = presentationIsCurrent;
            _layerIndex = owner._selectedLayerIndex;
            _navigationEpoch = owner._navigationEpoch;
            _inspectorRevision = owner._inspectorRevision;
            _bindingEpoch = owner._transitionBindingEpoch;
            _selectionVersion = Selection.ChangeVersion;
            _dpi = paper.DpiScale;
            _playing = Application.IsPlaying;
            _selection = Selection.ActiveObject;
            _selectedCount = owner._selectedTransitionNames.Count;
            if (_selectedCount == 1)
                _singleSelectedName = owner._selectedTransitionNames[0];
            else if (_selectedCount > 1)
                _selectedNames = selectedNamesSnapshot ?? owner._selectedTransitionNames.ToArray();
            _selectedName = owner._selectedTransitionName;
            _transitionName = transitionName;
            _transitionList = FindTransitionList(Controller, _layerIndex, owner._smPath, transition, out _transitionIndex);
            _parameterList = Controller.Parameters;
            _conditions = transition.Conditions;
        }

        internal bool IsCurrent
        {
            get
            {
                if (_owner._chromeClosed || _presentationIsCurrent?.Invoke() == false || Controller.IsDisposed
                    || !ReferenceEquals(Controller, _owner._controller)
                    || _inspectorRevision != _owner._inspectorRevision
                    || _navigationEpoch != _owner._navigationEpoch
                    || _bindingEpoch != _owner._transitionBindingEpoch
                    || _layerIndex != _owner._selectedLayerIndex
                    || _dpi != _paper.DpiScale
                    || _playing != Application.IsPlaying
                    || _selectionVersion != Selection.ChangeVersion
                    || !ReferenceEquals(_selection, Selection.ActiveObject)
                    || _owner._selectedStateName != null || _owner._selectedStateNames.Count != 0
                    || _owner._selectedTransitionName != _selectedName
                    || _selectedName == null
                    || _selectedCount != _owner._selectedTransitionNames.Count
                    || _transitionList == null || _transitionIndex < 0
                    || _transitionIndex >= _transitionList.Count
                    || !ReferenceEquals(_transitionList[_transitionIndex], Transition)
                    || Transition.Name != _transitionName
                    || !ReferenceEquals(_owner.FindTransition(_transitionName), Transition))
                    return false;

                bool selected = _selectedCount == 1 && _singleSelectedName == _transitionName;
                if (_selectedCount == 1 && _owner._selectedTransitionNames[0] != _singleSelectedName)
                    return false;
                if (_selectedCount > 1)
                {
                    if (_selectedNames == null || _selectedNames.Length != _selectedCount) return false;
                    for (int i = 0; i < _selectedNames.Length; i++)
                    {
                        if (_selectedNames[i] != _owner._selectedTransitionNames[i]) return false;
                        if (_selectedNames[i] == _transitionName) selected = true;
                    }
                }
                if (!selected) return false;

                List<AnimatorController.Transition>? currentList = FindTransitionList(
                    Controller, _layerIndex, _owner._smPath, Transition, out int currentIndex);
                return ReferenceEquals(currentList, _transitionList) && currentIndex == _transitionIndex;
            }
        }

        internal int ParameterCount { get { EnsureParameterSnapshot(); return _parameterNames!.Length; } }
        internal string[] ParameterNames { get { EnsureParameterSnapshot(); return _parameterNames!; } }

        internal bool IsConditionCurrent(int index, AnimatorController.Condition condition, ConditionMode? expectedMode = null)
        {
            if (!IsCurrent || !ReferenceEquals(Transition.Conditions, _conditions)
                || (uint)index >= (uint)_conditions.Count
                || !ReferenceEquals(_conditions[index], condition)
                || expectedMode.HasValue && condition.Mode != expectedMode.Value)
                return false;
            return true;
        }

        internal void Change(Action action)
        {
            if (!IsCurrent || Modal.IsOpen) return;
            Undo.Snapshot(Controller);
            action();
            _owner._transitionBindingEpoch++;
            _owner._graphDirty = true;
            _owner.BumpContent();
            _owner.BumpVisual();
        }

        internal void ChangeCondition(
            int index,
            AnimatorController.Condition condition,
            ConditionMode? expectedMode,
            Action action)
        {
            if (IsConditionCurrent(index, condition, expectedMode)) Change(action);
        }

        internal void ChangeConditionParameter(
            int conditionIndex,
            AnimatorController.Condition condition,
            ConditionMode expectedMode,
            int parameterIndex)
        {
            EnsureParameterSnapshot();
            if (!IsConditionCurrent(conditionIndex, condition, expectedMode)
                || (uint)parameterIndex >= (uint)_parameters!.Length
                || !ReferenceEquals(Controller.Parameters, _parameterList)
                || (uint)parameterIndex >= (uint)_parameterList.Count)
                return;

            ParameterSnapshot snapshot = _parameters[parameterIndex];
            AnimatorController.Parameter parameter = snapshot.Parameter;
            if (!ReferenceEquals(_parameterList[parameterIndex], parameter)
                || parameter.Name != snapshot.Name
                || parameter.Type != snapshot.Type)
                return;

            ChangeCondition(conditionIndex, condition, expectedMode, () => condition.ParamName = snapshot.Name);
        }

        internal void SelectGroupTransition()
        {
            if (!IsCurrent || _selectedName == _transitionName || Modal.IsOpen) return;
            _owner._selectedTransitionName = _transitionName;
            _owner.PublishGraphInspectorSelection();
        }

        private void EnsureParameterSnapshot()
        {
            if (_parameters != null) return;
            int count = _parameterList.Count;
            _parameters = new ParameterSnapshot[count];
            _parameterNames = new string[count];
            for (int i = 0; i < count; i++)
            {
                AnimatorController.Parameter parameter = _parameterList[i];
                string name = parameter.Name;
                _parameters[i] = new(parameter, name, parameter.Type);
                _parameterNames[i] = name;
            }
        }

        private readonly record struct ParameterSnapshot(
            AnimatorController.Parameter Parameter,
            string Name,
            AnimatorParameterType Type);

        private static List<AnimatorController.Transition>? FindTransitionList(
            AnimatorController controller,
            int layer,
            IReadOnlyList<string> path,
            AnimatorController.Transition transition,
            out int index)
        {
            index = -1;
            AnimatorController.StateMachine machine;
            try { machine = AnimatorControllerEditGraph.Machine(controller, layer, path); }
            catch (KeyNotFoundException) { return null; }
            catch (ArgumentOutOfRangeException) { return null; }

            List<AnimatorController.Transition>? list = FindInList(machine.Transitions, transition, out index);
            if (list != null) return list;
            list = FindInList(machine.AnyStateTransitions, transition, out index);
            if (list != null) return list;
            list = FindInList(machine.EntryTransitions, transition, out index);
            if (list != null) return list;
            return FindInList(machine.StateMachineTransitions, transition, out index);
        }

        private static List<AnimatorController.Transition>? FindInList(
            List<AnimatorController.Transition> list,
            AnimatorController.Transition transition,
            out int index)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (!ReferenceEquals(list[i], transition)) continue;
                index = i;
                return list;
            }
            index = -1;
            return null;
        }
    }
}
