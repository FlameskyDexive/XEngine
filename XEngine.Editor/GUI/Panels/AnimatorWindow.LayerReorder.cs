using System;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private bool CanDragLayers => _controller is { IsDisposed: false } && _controller.Layers.Count > 1
        && !_sidebarCollapsed && !Application.IsPlaying && !Origami.IsReadOnly && !Modal.IsOpen && !ContextMenu.IsOpen && _renameLayer == null;
    private readonly LayerListGeometry _layerListGeometry = new();
    private sealed class LayerListGeometry { internal float X, Y, Width, Height, Scroll; }

    private sealed class LayerReorderPayload : DragPayload
    {
        internal readonly AnimatorWindow Owner;
        internal readonly LayerTarget Target;
        private readonly long _session;
        private readonly (AnimatorController.Layer Layer, string Name, int Sync, bool Timing)[] _sequence;
        public override string DisplayName { get; }
        internal LayerReorderPayload(AnimatorWindow owner, LayerTarget target)
        {
            Owner = owner; Target = target; _session = owner._layerSession;
            var layers = target.Controller.Layers; DisplayName = layers[target.Index].Name;
            _sequence = new (AnimatorController.Layer, string, int, bool)[layers.Count];
            for (int i = 0; i < layers.Count; i++) _sequence[i] = (layers[i], layers[i].Name, layers[i].SyncedLayerIndex, layers[i].SyncedLayerAffectsTiming);
        }
        internal bool IsCurrent
        {
            get
            {
                if (!Owner.CanDragLayers || !Target.IsCurrent || _session != Owner._layerSession || Target.Controller.Layers.Count != _sequence.Length) return false;
                for (int i = 0; i < _sequence.Length; i++)
                {
                    var layer = Target.Controller.Layers[i]; var saved = _sequence[i];
                    if (!ReferenceEquals(layer, saved.Layer) || layer.Name != saved.Name || layer.SyncedLayerIndex != saved.Sync || layer.SyncedLayerAffectsTiming != saved.Timing) return false;
                }
                return true;
            }
        }
    }

    private bool LayerDropInside(Paper paper, Float2 pointer)
    {
        var g = _layerListGeometry;
        return DragDrop.CanReceive(paper) && pointer.X >= g.X && pointer.X < g.X + Math.Max(0, g.Width - 6)
            && pointer.Y >= g.Y && pointer.Y < g.Y + g.Height;
    }
    private int LayerInsertion(float y) => Math.Clamp((int)MathF.Floor((y - _layerListGeometry.Y + _layerListGeometry.Scroll + 20) / 40), 0, _controller!.Layers.Count);

    private void DrawLayerReorder(Paper paper, float height)
    {
        if (DragDrop.Payload is not LayerReorderPayload payload || !ReferenceEquals(payload.Owner, this)) return;
        if (!payload.IsCurrent || DragDrop.IsDropFrame) { DragDrop.Cancel(); return; }
        if (!DragDrop.CanReceive(paper)) return;
        bool inside = LayerDropInside(paper, paper.PointerPos);
        DragDrop.SetVisualMode(paper, inside ? DragVisualMode.Move : DragVisualMode.Rejected);
        if (!inside) return;
        float y = LayerInsertion(paper.PointerPos.Y) * 40 - _layerListGeometry.Scroll;
        paper.Box("layer_insertion").PositionType(PositionType.SelfDirected).Position(1, Math.Clamp(y, 0, Math.Max(0, height - 2)))
            .Size(Math.Max(0, _layerListGeometry.Width - 8), 2).BackgroundColor(EditorTheme.Purple400).IsNotInteractable();
    }

    private void FinishLayerReorder(Paper paper, Float2 pointer, float height)
    {
        if (DragDrop.Payload is not LayerReorderPayload payload || !ReferenceEquals(payload.Owner, this)) return;
        bool valid = payload.IsCurrent && paper.IsPointerReleased(PaperMouseBtn.Left) && LayerDropInside(paper, pointer);
        DragDrop.EndDrag(); if (!valid) return;
        int insertion = LayerInsertion(pointer.Y);
        int destination = AnimatorLayerEditing.ReorderDestination(payload.Target.Controller, payload.Target.Index, insertion);
        if (destination < 0) return;
        Undo.Snapshot(payload.Target.Controller);
        AnimatorLayerEditing.Reorder(payload.Target.Controller, payload.Target.Index, insertion);
        RetireNavigation(); ClearGraphNavigationSelection(); ReleaseGraphInspectorSelection();
        _selectedLayerIndex = destination; _layerFocusPending = destination; TrackLayerSelection();
        Origami.ScrollTo(LayerScrollId, new Float2(0, Math.Max(0, (destination + 1) * 40 - height)));
        _graphDirty = true; BumpContent(); BumpVisual();
    }

    private AnimatorController? _trackedLayerController;
    private AnimatorController.Layer? _trackedLayer;
    private string? _trackedLayerName;
    private object? _trackedRootStates;
    private void TrackLayerSelection()
    {
        _trackedLayerController = _controller;
        _trackedLayer = _controller != null && (uint)_selectedLayerIndex < (uint)_controller.Layers.Count ? _controller.Layers[_selectedLayerIndex] : null;
        _trackedLayerName = _trackedLayer?.Name;
        _trackedRootStates = _controller?.States;
    }
    private void OnAnimatorUndoRedo()
    {
        if (_controller is not { IsDisposed: false } controller) return;
        if (ReferenceEquals(controller, _trackedLayerController)
            && (_trackedLayer != null && (uint)_selectedLayerIndex < (uint)controller.Layers.Count && ReferenceEquals(controller.Layers[_selectedLayerIndex], _trackedLayer)
                || _trackedLayer == null && controller.Layers.Count == 0 && ReferenceEquals(controller.States, _trackedRootStates))) return;
        int selected = -1;
        if (ReferenceEquals(controller, _trackedLayerController))
        {
            for (int i = 0; i < controller.Layers.Count; i++)
                if (ReferenceEquals(controller.Layers[i], _trackedLayer)) { selected = i; break; }
            if (selected < 0 && _trackedLayerName != null)
                for (int i = 0; i < controller.Layers.Count; i++)
                    if (controller.Layers[i].Name == _trackedLayerName) { selected = i; break; }
        }
        RetireNavigation(); ClearGraphNavigationSelection(); ReleaseGraphInspectorSelection(); _smPath.Clear();
        _selectedLayerIndex = selected < 0 ? AnimatorControllerEditGraph.ClampLayer(controller, _selectedLayerIndex) : selected;
        TrackLayerSelection(); _graphDirty = true; BumpContent(); BumpVisual();
    }
}
