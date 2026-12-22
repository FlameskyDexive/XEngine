using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;
using AnimationCurve = XEngine.Runtime.AnimationCurve;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private readonly List<(string Path, AnimationClipEditorModel.Channel Channel, int Component, KeyFrame Key, string TypeName, string Property)> _curveClipboard = new();
    private sealed record CurveFieldIdentity(int Epoch, string Id);
    private readonly ConditionalWeakTable<AnimationCurve, ConditionalWeakTable<KeyFrame, CurveFieldIdentity>> _curveFieldIds = new();
    private long _curveFieldSequence;

    private string CurveFieldId(CurveTarget target)
    {
        var keys = _curveFieldIds.GetValue(target.Binding.Curve, static _ => new());
        if (!keys.TryGetValue(target.Key, out var identity) || identity.Epoch != _curveContextEpoch)
        {
            keys.Remove(target.Key);
            identity = new(_curveContextEpoch, "value_" + ++_curveFieldSequence); keys.Add(target.Key, identity);
        }
        return identity.Id;
    }

    private void CurveValueRange(out float min, out float max)
    {
        if (_curveDragSession is { } session && (_draggingKey || _draggingTangent != 0))
        {
            if (ValidateCurveTarget(session.Target, out _)) { min = session.Min; max = session.Max; return; }
            CompleteCurveDrag();
        }
        EnsureValueViewContext();
        if (_manualValueView) { min = _valueViewMin; max = _valueViewMax; return; }
        CurveDataRange(out min, out max, selectedOnly: false);
    }

    private void CurveDataRange(out float min, out float max, bool selectedOnly)
    {
        EnsureCurveBindings(); min = float.MaxValue; max = float.MinValue;
        for (int i = 0; i < _displayedCurves.Count; i++)
        {
            var keys = _displayedCurves[i].Curve.Keys;
            for (int k = 0; k < keys.Count; k++)
            { if (selectedOnly && !IsDisplayedCurveKeySelected(_displayedCurves[i], keys[k].Position)) continue;
                float v = DisplayCurveValue(_displayedCurves[i], keys[k].Value); if (!float.IsFinite(v)) continue; min = Math.Min(min, v); max = Math.Max(max, v); }
        }
        if (min > max) { min = 0; max = 1; }
        if ((double)max - min < .001)
        {
            double pad = Math.Max(.5, Math.Abs((double)min) * .05);
            min = (float)Math.Max(-float.MaxValue, min - pad);
            max = (float)Math.Min(float.MaxValue, max + pad);
        }
    }

    private float ScreenYToValue(float relY, float height, float min, float max)
        => (float)((double)min + (1 - (double)(relY - CurvePlotInset(height)) / CurvePlotHeight(height)) * ((double)max - min));

    private bool TryHitCurveKey(float x, float y, float width, float height, out CurveBinding binding, out int index)
    {
        binding = default; index = -1; if (y < 0 || y > height || x < 0 || x > width) return false;
        CurveValueRange(out float min, out float max);
        float areaH = CurvePlotHeight(height), best = DiamondRadiusPx * DiamondRadiusPx;
        for (int i = 0; i < _displayedCurves.Count; i++)
        {
            var item = _displayedCurves[i]; var keys = item.Curve.Keys;
            for (int k = 0; k < keys.Count; k++)
            {
                float dx = _model.TimeToScreenX(keys[k].Position, width) - x;
                float dy = CurvePlotInset(height) + areaH - (float)(((double)DisplayCurveValue(item, keys[k].Value) - min) / ((double)max - min) * areaH) - y;
                float distance = dx * dx + dy * dy;
                if (distance >= best) continue;
                best = distance; binding = item; index = k;
            }
        }
        return index >= 0;
    }

    private void SelectCurveKey(CurveBinding binding, int index)
        => _model.SelectKeyframe(binding.Path, binding.Channel, index, binding.Curve.Keys[index].Position, binding.Component, false, binding.TypeName, binding.Property);

    private bool AddDisplayedCurveKeys(float time)
    {
        EnsureCurveBindings();
        return AddCurveKeys(_displayedCurves, time);
    }

    private bool AddCurveKeys(IReadOnlyList<CurveBinding> bindings, float time)
    {
        if (!CanEditCurve || bindings.Count == 0 || !float.IsFinite(time)) return false;
        time = Math.Max(0, _model.SnapToFrame(time)); bool any = false;
        for (int i = 0; i < bindings.Count; i++)
            if (AnimationClipEditorModel.IndexOfKeyNear(bindings[i].Curve, time) < 0) { any = true; break; }
        if (!any) return false;
        return EditCurves(bindings, "Add Curve Keys", () =>
        {
            for (int i = 0; i < bindings.Count; i++)
            {
                var item = bindings[i]; var curve = item.Curve;
                if (AnimationClipEditorModel.IndexOfKeyNear(curve, time) >= 0) continue;
                float value = curve.Keys.Count > 0 ? curve.Evaluate(time)
                    : item.Channel == AnimationClipEditorModel.Channel.Scale || (item.Channel == AnimationClipEditorModel.Channel.Rotation && item.Component == 3) ? 1 : 0;
                curve.Keys.Add(item.Boolean ? AnimationScalarBinding.NewBooleanKey(time, value) : new KeyFrame(time, value)); curve.RecalculateNonFreeTangents();
            }
            if (time > _model.Clip!.Duration) _model.Clip.Duration = time;
        });
    }

    private void HandleCurveClick(float x, float y, float width, float height)
    {
        if (!_showCurves) return;
        if (TryHitCurveKey(x, y, width, height, out var binding, out int index)) { SelectCurveKey(binding, index); return; }
        if (!_curveOverlayAll && y >= 0 && y <= height && x >= 0 && x <= width)
            AddDisplayedCurveKeys(_model.ScreenXToTime(x, width));
    }

    private void HandleCurveDragStart(float x, float y, float width, float height)
    {
        if (!_showCurves) return;
        CompleteCurveDrag(); if (_curveOverlayAll || !CanEditCurve) return;
        if (TryBeginTangentDrag(x, y, width, height)) return;
        if (!TryHitCurveKey(x, y, width, height, out var binding, out int index)) return;
        SelectCurveKey(binding, index);
        CurveValueRange(out float min, out float max);
        _ = new CurveDragSession(this, CaptureCurveTarget(binding, index), min, max); _draggingKey = true;
    }

    private void HandleCurveDragging(float x, float y, float width, float height, Paper paper)
    {
        if (!_showCurves) return;
        var session = _curveDragSession; if (session == null) return;
        if (_draggingTangent != 0) { HandleTangentDragging(x, y, width, height); return; }
        if (!_draggingKey) return;
        float time = Math.Max(0, _model.ScreenXToTime(x, width)); if (!Ctrl(paper)) time = _model.SnapToFrame(time);
        float value = ScreenYToValue(y, height, session.Min, session.Max);
        if (!float.IsFinite(time) || !float.IsFinite(value)) return;
        session.Apply(index =>
        {
            var binding = session.Target.Binding; var curve = binding.Curve;
            int occupied = AnimationClipEditorModel.IndexOfKeyNear(curve, time);
            // Avoid merging two distinct keys during a drag; key identity stays unambiguous.
            if (occupied >= 0 && occupied != index) return;
            var key = curve.Keys[index].WithPosition(time); key.Value = binding.Boolean ? AnimationScalarBinding.KeyValue(value) : value; curve.Keys[index] = key;
            curve.RecalculateNonFreeTangents();
            int next = AnimationClipEditorModel.IndexOfKeyNear(curve, time); SelectCurveKey(binding, next);
            session.Target = CaptureCurveTarget(binding, next);
            if (time > session.Target.Clip.Duration) session.Target.Clip.Duration = time;
        });
    }

    private bool DeleteDisplayedCurveKeys()
    {
        var bindings = KeyOperationBindings; if (!CanEditCurve || !_model.HasKeyframeSelection) return false;
        var affected = new List<CurveBinding>();
        for (int i = 0; i < bindings.Count; i++)
        {
            var item = bindings[i];
            for (int k = 0; k < item.Curve.Keys.Count; k++)
                if (IsDisplayedCurveKeySelected(item, item.Curve.Keys[k].Position)) { affected.Add(item); break; }
        }
        return EditCurves(affected, "Delete Curve Keys", () =>
        {
            for (int i = 0; i < affected.Count; i++)
            {
                var item = affected[i]; var keys = item.Curve.Keys;
                for (int k = keys.Count - 1; k >= 0; k--)
                    if (IsDisplayedCurveKeySelected(item, keys[k].Position)) keys.RemoveAt(k);
                item.Curve.RecalculateNonFreeTangents();
            }
            _model.ClearKeyframeSelection();
        });
    }

    private void CopyDisplayedCurveKeys()
    {
        var bindings = KeyOperationBindings; _curveClipboard.Clear(); float first = float.MaxValue;
        for (int i = 0; i < bindings.Count; i++)
        {
            var item = bindings[i]; var keys = item.Curve.Keys;
            for (int k = 0; k < keys.Count; k++)
                if (IsDisplayedCurveKeySelected(item, keys[k].Position))
                { _curveClipboard.Add((item.Path, item.Channel, item.Component, keys[k].WithPosition(keys[k].Position), item.TypeName, item.Property)); first = Math.Min(first, keys[k].Position); }
        }
        for (int i = 0; i < _curveClipboard.Count; i++)
        { var item = _curveClipboard[i]; _curveClipboard[i] = (item.Path, item.Channel, item.Component, item.Key.WithPosition(item.Key.Position - first), item.TypeName, item.Property); }
    }

    private bool PasteDisplayedCurveKeys(float time)
    {
        var bindings = KeyOperationBindings; if (!CanEditCurve || !float.IsFinite(time)) return false;
        var affected = new List<CurveBinding>();
        for (int i = 0; i < bindings.Count; i++)
        {
            var binding = bindings[i];
            for (int k = 0; k < _curveClipboard.Count; k++)
            { var item = _curveClipboard[k]; if (item.Path == binding.Path && item.Channel == binding.Channel && item.Component == binding.Component && item.TypeName == binding.TypeName && item.Property == binding.Property) { affected.Add(binding); break; } }
        }
        return EditCurves(affected, "Paste Curve Keys", () =>
        {
            for (int i = 0; i < affected.Count; i++)
            {
                var binding = affected[i]; var curve = binding.Curve;
                for (int k = 0; k < _curveClipboard.Count; k++)
                {
                    var item = _curveClipboard[k];
                    if (item.Path != binding.Path || item.Channel != binding.Channel || item.Component != binding.Component || item.TypeName != binding.TypeName || item.Property != binding.Property) continue;
                    float target = Math.Max(0, _model.SnapToFrame(time + item.Key.Position));
                    int index = AnimationClipEditorModel.IndexOfKeyNear(curve, target);
                    var key = item.Key.WithPosition(target);
                    if (binding.Boolean) key.Value = AnimationScalarBinding.KeyValue(key.Value);
                    if (index < 0) curve.Keys.Add(key); else curve.Keys[index] = key;
                    if (target > _model.Clip!.Duration) _model.Clip.Duration = target;
                }
                curve.RecalculateNonFreeTangents();
            }
        });
    }

    private void SetCurveValue(CurveTarget target, float value)
    {
        if (!float.IsFinite(value) || !ValidateCurveTarget(target, out int index)) return;
        void Set(int k) { target.Binding.Curve.Keys[k].Value = target.Binding.Boolean ? AnimationScalarBinding.KeyValue(value) : value; target.Binding.Curve.RecalculateNonFreeTangents(); }
        if (_curveDragSession is { } session && session.Target == target) session.Apply(Set);
        else EditCurves(new[] { target.Binding }, "Set Curve Value", () => Set(index));
    }

    private void DrawCurveKeyInspector(Paper paper, float width)
    {
        if (!TrySelectedDisplayedCurve(out _, out _)) return;
        EnsureCurveBindings();
        for (int i = 0; i < _displayedCurves.Count; i++)
        {
            var binding = _displayedCurves[i];
            if (binding.Path != _model.SelectedBonePath || binding.Channel != _model.SelectedChannel
                || (binding.Property.Length > 0 && (binding.TypeName != _model.SelectedTypeName || binding.Property != _model.SelectedProperty))) continue;
            int index = AnimationClipEditorModel.IndexOfKeyNear(binding.Curve, _model.SelectedKeyframeTime); if (index < 0) continue;
            var target = CaptureCurveTarget(binding, index);
            using (paper.Row("animclip_curve_kv" + binding.Component).Width(width).Height(20).ColBetween(4).Enter())
            {
                using var editScope = new Undo.NumericFieldScope(() => new CurveDragSession(this, target),
                    () => new CurveDragSession(this, target), "animation_curve");
                Origami.Label(paper, "label", binding.Property.Length > 0 ? binding.Property : AnimationClipEditorModel.ComponentLabel(binding.Channel, binding.Component)).Show();
                // Delayed text fields keep their pending text while focused. A new binding/key/session
                // must get a new control identity so old text cannot commit through its new callback.
                Origami.NumericField(paper, CurveFieldId(target), DisplayCurveValue(binding, target.Key.Value), value => SetCurveValue(target, value))
                    .Format("F3").Height(20).ReadOnly(!CanEditCurve).Delayed().Show();
            }
        }
    }

    private void DrawCurvesContent(Canvas canvas, Rect rect, float width, float height)
    {
        EnsureCurveBindings(); var font = _font ?? EditorTheme.Font; var origin = rect.Min;
        if (_displayedCurves.Count == 0)
        {
            if (font != null) canvas.DrawText("No matching curves", origin.X + 6, origin.Y + 4,
                AnimationEditorChrome.TextBright32, 12, font);
            return;
        }
        float areaY = origin.Y + CurvePlotInset(height), areaH = CurvePlotHeight(height);
        CurveValueRange(out float min, out float max); double range = (double)max - min;
        DrawCurveAxes(canvas, origin, width, height, min, max);
        for (int i = 0; i < _displayedCurves.Count; i++)
        {
            var binding = _displayedCurves[i]; var curve = binding.Curve;
            Color32 color = _curveOverlayAll ? binding.Channel switch
            { AnimationClipEditorModel.Channel.Rotation => RotColor, AnimationClipEditorModel.Channel.Scale => SclColor, _ => PosColor }
                : binding.Component switch { 0 => CompX, 1 => CompY, 2 => CompZ, _ => CompW };
            canvas.SetStrokeColor(color); canvas.SetStrokeWidth(1.5f);
            SampleCurve(canvas, curve, origin, width, areaY, areaH, min, range, binding.Boolean);
            for (int k = 0; k < curve.Keys.Count; k++)
            {
                var key = curve.Keys[k]; float x = origin.X + _model.TimeToScreenX(key.Position, width);
                float y = areaY + areaH - (float)(((double)DisplayCurveValue(binding, key.Value) - min) / range * areaH);
                bool selected = IsDisplayedCurveKeySelected(binding, key.Position);
                canvas.CircleFilled(x, y, 3, selected ? SelectedColor : color);
            }
        }
        if (!_curveOverlayAll) DrawSelectedTangentHandles(canvas, origin, width, areaY, areaH, min, range);
        float px = origin.X + _model.TimeToScreenX((float)_playbackTime, width);
        canvas.SetStrokeColor(PlayheadColor); canvas.SetStrokeWidth(1.5f);
        canvas.BeginPath();
        canvas.MoveTo(px, areaY); canvas.LineTo(px, areaY + areaH); canvas.Stroke();
    }

    private bool IsDisplayedCurveKeySelected(CurveBinding binding, float time)
        => QueryDopesheet ? IsSheetTimeSelected(binding, time) : _model.IsKeySelected(binding.Path, binding.Channel, time, binding.TypeName, binding.Property)
           && (_model.SelectedComponentIndex < 0 || binding.Component == _model.SelectedComponentIndex);

    private static float DisplayCurveValue(CurveBinding binding, float value)
        => binding.Boolean ? AnimationScalarBinding.DisplayValue(value) : value;
}
