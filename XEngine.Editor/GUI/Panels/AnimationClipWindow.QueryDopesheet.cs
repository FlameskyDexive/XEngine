using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.PaperUI;
using XEngine.Runtime;
using Row = XEngine.Editor.AnimationEditor.AnimationClipEditorModel.PropertyRow;
using Kind = XEngine.Editor.AnimationEditor.AnimationClipEditorModel.PropertyRowKind;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private readonly record struct QueryRow(Kind Kind, string Path, AnimationClipEditorModel.Channel Channel,
        int Component, string Type = "", string Property = "");
    private readonly record struct SheetKey(CurveBinding Binding, KeyFrame Key);
    private readonly Dictionary<QueryRow, List<CurveBinding>> _queryRows = new();
    private readonly List<SheetKey> _sheetKeys = new();
    private bool _sheetSelectionOwned;
    private AnimationClip? _sheetMarqueeClip;
    private GameObject? _sheetMarqueeRoot;
    private int _sheetMarqueeEpoch, _sheetMarqueeContent, _sheetMarqueeStructure;
    private long _sheetMarqueeSelection;
    private readonly List<CurveBinding> _sheetDragBindings = new();
    private CurvesState? _sheetDragBefore, _sheetDragAfter;
    private AnimationClip? _sheetDragClip;
    private GameObject? _sheetDragRoot;
    private int _sheetDragEpoch;
    private long _sheetDragSelection;
    private bool _sheetDragChanged;
    private SheetQueryEditSession? _sheetQuerySession;
    private sealed class SheetQueryEditSession : ITextInputEditSession
    {
        private AnimationClipWindow? _owner;
        internal SheetQueryEditSession(AnimationClipWindow owner) { _owner = owner; Undo.TrackAssetEdit(this); }
        public void Apply(Action mutation) { if (_owner != null) mutation(); }
        public void Complete(bool cancel)
        {
            var owner = _owner; if (owner == null) return; _owner = null;
            Undo.UntrackAssetEdit(this); owner._sheetQuerySession = null; owner.FinishSheetQueryDrag(cancel);
        }
    }
    private bool QueryDopesheet => !_showCurves && _searchQuery.IsActive;

    private static QueryRow QueryRowId(Row row) => row.Kind == Kind.Bone
        ? new(Kind.Bone, row.BonePath, default, -1)
        : new(row.Kind, row.BonePath, row.Channel, row.Kind == Kind.Component ? row.Component : -1,
            row.Kind is Kind.Generic or Kind.BlendShape ? row.TypeName : "",
            row.Kind is Kind.Generic or Kind.BlendShape ? row.Property : "");

    private void IndexQueryBinding(CurveBinding binding)
    {
        void Add(QueryRow id)
        {
            if (!_queryRows.TryGetValue(id, out var list)) _queryRows.Add(id, list = new());
            list.Add(binding);
        }
        if (binding.Channel is AnimationClipEditorModel.Channel.Generic or AnimationClipEditorModel.Channel.BlendShape)
            Add(new(binding.Channel == AnimationClipEditorModel.Channel.Generic ? Kind.Generic : Kind.BlendShape,
                binding.Path, binding.Channel, -1, binding.TypeName, binding.Property));
        else
        {
            Add(new(Kind.Bone, binding.Path, default, -1));
            Add(new(Kind.Channel, binding.Path, binding.Channel, -1));
            Add(new(Kind.Component, binding.Path, binding.Channel, binding.Component));
        }
    }

    private IReadOnlyList<CurveBinding> QueryRowBindings(Row row)
    {
        EnsureCurveBindings();
        return _queryRows.TryGetValue(QueryRowId(row), out var bindings) ? bindings : Array.Empty<CurveBinding>();
    }

    private void FillDopesheetTimes(Row row, List<float> times, float start, float end)
    {
        if (!_searchQuery.IsActive) { _model.FillRowKeyTimes(row, times, start, end); return; }
        times.Clear(); var bindings = QueryRowBindings(row);
        for (int i = 0; i < bindings.Count; i++)
        {
            var keys = bindings[i].Curve.Keys; int lo = 0, hi = keys.Count;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (keys[mid].Position < start) lo = mid + 1; else hi = mid; }
            for (int k = lo; k < keys.Count && keys[k].Position <= end; k++)
            {
                bool found = false;
                for (int t = 0; t < times.Count; t++) if (AnimationClipEditorModel.Near(times[t], keys[k].Position)) { found = true; break; }
                if (!found) times.Add(keys[k].Position);
            }
        }
    }

    private bool TryHitQueryRow(Row row, float time, float radius, out float hitTime)
    {
        hitTime = float.NaN; var bindings = QueryRowBindings(row); float best = radius;
        for (int i = 0; i < bindings.Count; i++)
        {
            var keys = bindings[i].Curve.Keys;
            for (int k = 0; k < keys.Count; k++)
            {
                float distance = Math.Abs(time - keys[k].Position);
                if (distance < best) { best = distance; hitTime = keys[k].Position; }
            }
        }
        return float.IsFinite(hitTime);
    }

    private bool IsSheetKeySelected(CurveBinding binding, KeyFrame key)
    {
        if (!_model.HasKeyframeSelection || !_model.IsKeySelected(binding.Path, binding.Channel, key.Position, binding.TypeName, binding.Property)) return false;
        for (int i = 0; i < _sheetKeys.Count; i++)
            if (_sheetKeys[i].Binding == binding && ReferenceEquals(_sheetKeys[i].Key, key)) return true;
        return false;
    }

    private bool IsSheetTimeSelected(CurveBinding binding, float time)
    {
        if (!_sheetSelectionOwned) return _model.IsKeySelected(binding.Path, binding.Channel, time, binding.TypeName, binding.Property)
            && (_model.SelectedComponentIndex < 0 || binding.Component == _model.SelectedComponentIndex);
        int index = AnimationClipEditorModel.IndexOfKeyNear(binding.Curve, time);
        return index >= 0 && IsSheetKeySelected(binding, binding.Curve.Keys[index]);
    }

    private bool IsDopesheetRowSelected(Row row, float time)
    {
        if (!_searchQuery.IsActive) return _model.IsKeySelected(row.BonePath, row.Channel, time, row.TypeName, row.Property);
        var bindings = QueryRowBindings(row);
        for (int i = 0; i < bindings.Count; i++) if (IsSheetTimeSelected(bindings[i], time)) return true;
        return false;
    }

    private void SelectQueryRowTime(Row row, float time, bool additive, bool toggle = true)
    {
        var bindings = QueryRowBindings(row); PruneSheetKeys();
        _sheetSelectionOwned = true;
        if (!additive) _sheetKeys.Clear();
        for (int i = 0; i < bindings.Count; i++)
        {
            var binding = bindings[i]; int index = AnimationClipEditorModel.IndexOfKeyNear(binding.Curve, time);
            if (index < 0) continue;
            var key = new SheetKey(binding, binding.Curve.Keys[index]); int found = -1;
            for (int k = 0; k < _sheetKeys.Count; k++)
                if (_sheetKeys[k].Binding == binding && ReferenceEquals(_sheetKeys[k].Key, key.Key)) { found = k; break; }
            if (found < 0) _sheetKeys.Add(key); else if (toggle && additive) _sheetKeys.RemoveAt(found);
        }
        SyncSheetSelection();
    }

    private void SyncSheetSelection()
    {
        _model.ClearKeyframeSelection();
        for (int i = 0; i < _sheetKeys.Count; i++)
        {
            var item = _sheetKeys[i]; var b = item.Binding;
            if (!_model.IsKeySelected(b.Path, b.Channel, item.Key.Position, b.TypeName, b.Property))
                _model.SelectKeyframe(b.Path, b.Channel, AnimationClipEditorModel.IndexOfKeyNear(b.Curve, item.Key.Position),
                    item.Key.Position, -1, true, b.TypeName, b.Property);
        }
    }

    private void MarqueeQueryRows(int r0, int r1, float t0, float t1, bool additive)
    {
        _sheetSelectionOwned = true;
        if (!additive) _sheetKeys.Clear();
        if (r0 > r1) (r0, r1) = (r1, r0);
        if (t0 > t1) (t0, t1) = (t1, t0);
        for (int r = Math.Max(0, r0); r <= r1 && r < _rows.Count; r++)
        {
            var row = _rows[r]; if (row.Kind == Kind.Bone) continue;
            FillDopesheetTimes(row, _rowTimes, t0 - AnimationClipEditorModel.KeyTimeEpsilon, t1 + AnimationClipEditorModel.KeyTimeEpsilon);
            for (int k = 0; k < _rowTimes.Count; k++) SelectQueryRowTime(row, _rowTimes[k], true, false);
        }
        SyncSheetSelection();
    }

    private void BeginSheetQueryDrag()
    {
        CompleteSheetQueryDrag(); EnsureCurveBindings(); PruneSheetKeys();
        if (!CanEditCurve || _sheetKeys.Count == 0) return;
        _sheetDragBindings.Clear();
        for (int i = 0; i < _sheetKeys.Count; i++)
            if (!_sheetDragBindings.Contains(_sheetKeys[i].Binding)) _sheetDragBindings.Add(_sheetKeys[i].Binding);
        _sheetDragClip = _model.Clip; _sheetDragRoot = _model.Root;
        _sheetDragEpoch = _curveContextEpoch; _sheetDragSelection = Selection.ChangeVersion;
        _sheetDragChanged = false;
        _sheetDragBefore = _sheetDragAfter = CaptureCurves(_sheetDragClip!, _sheetDragBindings);
        _sheetQuerySession = new(this);
        _draggingKey = true;
    }

    private void MoveSheetQueryKeys(float delta)
    {
        ReconcileReadOnlyVisibility(); EnsureCurveBindings();
        if (_sheetDragBefore == null || _sheetDragAfter == null || !float.IsFinite(delta) || !CanEditCurve
            || !ReferenceEquals(_sheetDragClip, _model.Clip) || !ReferenceEquals(_sheetDragRoot, _model.Root)
            || _sheetDragEpoch != _curveContextEpoch || _sheetDragSelection != Selection.ChangeVersion)
        { CompleteSheetQueryDrag(); return; }
        for (int i = 0; i < _sheetDragAfter.Curves.Length; i++)
        {
            var state = _sheetDragAfter.Curves[i];
            if (!_eligibleCurves.Contains(state.Binding) || !BindingStillExists(_model.Clip!, state.Binding)
                || !SameKeys(state.Binding.Curve, state.Keys)) { CompleteSheetQueryDrag(); return; }
        }
        for (int i = 0; i < _sheetKeys.Count; i++)
            if (!SheetKeyStillExists(_sheetKeys[i])) { CompleteSheetQueryDrag(); return; }
        // Validate the whole move before modifying anything; never merge into an unselected key.
        for (int i = 0; i < _sheetKeys.Count; i++)
        {
            var item = _sheetKeys[i]; float next = Math.Max(0, item.Key.Position + delta);
            if (!float.IsFinite(next)) return;
            int occupied = AnimationClipEditorModel.IndexOfKeyNear(item.Binding.Curve, next);
            if (occupied >= 0 && !IsSheetKeySelected(item.Binding, item.Binding.Curve.Keys[occupied])) return;
            for (int j = 0; j < i; j++)
                if (_sheetKeys[j].Binding == item.Binding
                    && AnimationClipEditorModel.Near(Math.Max(0, _sheetKeys[j].Key.Position + delta), next)) return;
        }
        for (int i = 0; i < _sheetKeys.Count; i++)
        {
            var item = _sheetKeys[i]; var keys = item.Binding.Curve.Keys;
            for (int k = 0; k < keys.Count; k++) if (ReferenceEquals(keys[k], item.Key))
            { keys.RemoveAt(k); break; }
        }
        for (int i = 0; i < _sheetKeys.Count; i++)
        {
            var item = _sheetKeys[i]; var key = item.Key.WithPosition(Math.Max(0, item.Key.Position + delta));
            item.Binding.Curve.Keys.Add(key); _sheetKeys[i] = new(item.Binding, key);
            _model.Clip!.Duration = Math.Max(_model.Clip.Duration, key.Position);
        }
        for (int i = 0; i < _sheetDragBindings.Count; i++) _sheetDragBindings[i].Curve.RecalculateNonFreeTangents();
        _sheetDragChanged = delta != 0 || _sheetDragChanged;
        _sheetDragAfter = CaptureCurves(_model.Clip!, _sheetDragBindings);
        SyncSheetSelection(); _dragKeyFromTime += delta; _model.BumpContent(); _model.BumpVisual();
    }

    private bool SheetKeyStillExists(SheetKey item)
    {
        if (_model.Clip is not { IsDisposed: false } clip || !BindingStillExists(clip, item.Binding)) return false;
        for (int k = 0; k < item.Binding.Curve.Keys.Count; k++)
            if (ReferenceEquals(item.Binding.Curve.Keys[k], item.Key)) return true;
        return false;
    }

    private void PruneSheetKeys()
    {
        for (int i = _sheetKeys.Count - 1; i >= 0; i--)
            if (!_eligibleCurves.Contains(_sheetKeys[i].Binding) || !SheetKeyStillExists(_sheetKeys[i])) _sheetKeys.RemoveAt(i);
    }

    private void CompleteSheetQueryDrag() => _sheetQuerySession?.Complete(false);

    private void FinishSheetQueryDrag(bool cancel)
    {
        var before = _sheetDragBefore; var after = _sheetDragAfter; var clip = _sheetDragClip;
        _sheetDragBefore = _sheetDragAfter = null; _sheetDragClip = null; _sheetDragRoot = null;
        _sheetDragBindings.Clear();
        if (_sheetDragChanged && clip != null && !clip.IsDisposed && before != null && after != null)
        {
            if (cancel) RestoreCurves(new(clip), new(this), after, before);
            else RegisterCurveChange(clip, before, after, "Move Animation Keys");
        }
        _sheetDragChanged = false; _draggingKey = false;
    }

    private void RetireSheetQueryInteraction()
    {
        CompleteSheetQueryDrag();
        // Model KeyRef groups components. Retiring an exact sheet selection must not
        // reinterpret it as permission to edit its sibling components in another mode.
        if (_sheetSelectionOwned) _model.ClearKeyframeSelection();
        _sheetKeys.Clear(); _sheetSelectionOwned = false; _marquee = false;
        _sheetMarqueeClip = null; _sheetMarqueeRoot = null;
        _draggingKey = false; _dragUndoArmed = false; _skipNextClick = false;
    }

    private void BeginQueryMarquee(float x, float y, bool additive)
    {
        _marquee = true; _marqueeAdditive = additive;
        _marqueeX0 = _marqueeX1 = x; _marqueeY0 = _marqueeY1 = y;
        _sheetMarqueeClip = _model.Clip; _sheetMarqueeRoot = _model.Root;
        _sheetMarqueeEpoch = _curveContextEpoch; _sheetMarqueeSelection = Selection.ChangeVersion;
        _sheetMarqueeContent = _model.ContentStamp; _sheetMarqueeStructure = _model.ScalarStructureRevision;
    }

    private bool QueryMarqueeValid => ReferenceEquals(_sheetMarqueeClip, _model.Clip)
        && ReferenceEquals(_sheetMarqueeRoot, _model.Root) && _sheetMarqueeEpoch == _curveContextEpoch
        && _sheetMarqueeSelection == Selection.ChangeVersion && _sheetMarqueeContent == _model.ContentStamp
        && _sheetMarqueeStructure == _model.ScalarStructureRevision && !ReadOnlyPropertiesHidden;

    private IReadOnlyList<CurveBinding> KeyOperationBindings
    { get { EnsureCurveBindings(); if (QueryDopesheet) PruneSheetKeys(); return QueryDopesheet ? _eligibleCurves : _displayedCurves; } }

    private bool IsKeyOperationBinding(CurveBinding binding)
    {
        EnsureCurveBindings(); return QueryDopesheet ? _eligibleCurves.Contains(binding) : IsDisplayed(binding);
    }

    private bool TextFieldOwnsKeyboard(Paper paper)
    {
        if (_queryField.OwnsKeyboard(paper)) return true;
        // OnGUI runs before rebuilding this frame's field subtree. Its previous focus
        // owner remains authoritative even while that subtree's handlers are cleared.
        if (_hierarchySearchFocusId != 0 && paper.FocusedElementId == _hierarchySearchFocusId) return true;
        var focused = paper.FindElementByID(paper.FocusedElementId);
        if (!focused.IsValid) return false;
        if (focused.Data.OnTextInput != null) return true;
        for (int i = 0; i < focused.Data.ChildIndices.Count; i++)
            if (paper.GetElementData(focused.Data.ChildIndices[i]).OnTextInput != null) return true;
        return false;
    }
}
