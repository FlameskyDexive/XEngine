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
    private bool CanDragParameters => !Application.IsPlaying && !Modal.IsOpen && !ContextMenu.IsOpen
        && !Origami.IsReadOnly && _parameterSearch.Length == 0 && _parameterFilter == AnimatorParameterFilter.Name && _parameterRename == null;

    // Last completed viewport layout; scroll is read from the current ScrollView declaration.
    private readonly ParameterListGeometry _parameterListGeometry = new();
    private sealed class ParameterListGeometry { internal float X, Y, Width, Height, Scroll; }

    private sealed class ParameterReorderPayload : DragPayload
    {
        internal readonly AnimatorWindow Owner;
        internal readonly ParameterTarget Target;
        private readonly (AnimatorController.Parameter Parameter, string Name, AnimatorParameterType Type)[] _sequence;
        public override string DisplayName => Target.Name;
        internal ParameterReorderPayload(AnimatorWindow owner, ParameterTarget target)
        {
            Owner = owner; Target = target;
            var list = target.Controller.Parameters;
            _sequence = new (AnimatorController.Parameter, string, AnimatorParameterType)[list.Count];
            for (int i = 0; i < list.Count; i++) _sequence[i] = (list[i], list[i].Name, list[i].Type);
        }
        internal bool IsCurrent
        {
            get
            {
                if (!Owner.CanDragParameters || !Target.CanAuthor || Target.Controller.Parameters.Count != _sequence.Length) return false;
                for (int i = 0; i < _sequence.Length; i++)
                {
                    var p = Target.Controller.Parameters[i]; var saved = _sequence[i];
                    if (!ReferenceEquals(p, saved.Parameter) || p.Name != saved.Name || p.Type != saved.Type) return false;
                }
                return true;
            }
        }
    }

    private void DrawParameterReorder(Paper paper, ParameterListGeometry geometry, float scroll, float listHeight)
    {
        geometry.Scroll = scroll;
        if (DragDrop.Payload is not ParameterReorderPayload payload || !ReferenceEquals(payload.Owner, this)) return;
        if (!payload.IsCurrent) { DragDrop.Cancel(); return; }
        // Only the source's actual OnDragEnd can commit. ClearInput/focus loss is
        // a cancellation, even if DragDrop observed a synthetic button-up.
        if (DragDrop.IsDropFrame) { DragDrop.Cancel(); return; }
        if (!DragDrop.CanReceive(paper)) return;
        var pointer = paper.PointerPos;
        // Use the release position rather than Paper's previous hover path. Exclude the
        // scrollbar gutter, clipped rows and every other window/graph on this Paper.
        bool inside = pointer.X >= geometry.X && pointer.X < geometry.X + Math.Max(0, geometry.Width - 6)
            && pointer.Y >= geometry.Y && pointer.Y < geometry.Y + geometry.Height;
        if (!inside) { DragDrop.SetVisualMode(paper, DragVisualMode.Rejected); return; }
        int insertion = ParameterInsertion(pointer.Y, geometry, payload.Target.Controller.Parameters.Count);
        DragDrop.SetVisualMode(paper, DragVisualMode.Move);
        float y = 2 + insertion * 24 - scroll;
        paper.Box("parameter_insertion").PositionType(PositionType.SelfDirected).Position(1, Math.Clamp(y, 0, Math.Max(0, listHeight - 2)))
            .Size(Math.Max(0, geometry.Width - 8), 2).BackgroundColor(EditorTheme.Purple400).IsNotInteractable();
    }

    private static int ParameterInsertion(float y, ParameterListGeometry geometry, int count)
        => Math.Clamp((int)MathF.Floor((y - geometry.Y - 2 + geometry.Scroll + 12) / 24), 0, count);

    private void FinishParameterReorder(Paper paper, Float2 pointer, float listHeight)
    {
        if (DragDrop.Payload is not ParameterReorderPayload payload || !ReferenceEquals(payload.Owner, this)) return;
        var g = _parameterListGeometry;
        bool valid = payload.IsCurrent && DragDrop.CanReceive(paper) && paper.IsPointerReleased(PaperMouseBtn.Left)
            && pointer.X >= g.X && pointer.X < g.X + Math.Max(0, g.Width - 6) && pointer.Y >= g.Y && pointer.Y < g.Y + g.Height;
        DragDrop.EndDrag();
        if (!valid) return;
        var controller = payload.Target.Controller;
        int from = payload.Target.Index, insertion = ParameterInsertion(pointer.Y, g, controller.Parameters.Count);
        int destination = insertion > from ? insertion - 1 : insertion;
        if (destination == from) return;
        Undo.Snapshot(controller);
        var parameter = controller.Parameters[from]; controller.Parameters.RemoveAt(from); controller.Parameters.Insert(destination, parameter);
        RetireParameterInteraction(); _selectedParamIndex = destination; _parameterFocusPending = destination;
        Origami.ScrollTo(ParameterScrollId, new Float2(0, Math.Max(0, (destination + 1) * 24 + 5 - listHeight)));
        BumpContent(); BumpVisual();
    }
}
