// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.AnimationEditor;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;

using AnimationCurve = XEngine.Runtime.AnimationCurve;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private int _draggingTangent; // 0 none, -1 in, +1 out
    private const float TangentHandleLen = 40f;
    private const float TangentHandleHit = 8f;

    public bool ShowCurves
    {
        get => _showCurves;
        set
        {
            if (_showCurves == value) return;
            CancelScrollView(); _manualValueView = false;
            CompleteCurveDrag(); RetireSheetQueryInteraction();
            // The old content will no longer receive a pointer release. Keep edits already
            // made by a key drag, but cancel an unfinished marquee without selecting its box.
            _draggingKey = false; _draggingTangent = 0; _dragUndoArmed = false;
            _marquee = false; _marqueeAdditive = false; _skipNextClick = false;
            _timelineHovered = false;
            _curveContextEpoch++; _showCurves = value; _model.BumpVisual();
        }
    }

    public bool ApplyTangentPreset(string preset)
    {
        if (preset is not ("Auto" or "ClampedAuto" or "FreeSmooth" or "Flat" or "Broken")) return false;
        return EditSelectedCurveKey((curve, index) =>
        {
            var key = curve.Keys[index];
            switch (preset)
            {
                case "Auto": key.InTangentMode = key.OutTangentMode = AnimationTangentMode.Auto; break;
                case "ClampedAuto": key.InTangentMode = key.OutTangentMode = AnimationTangentMode.ClampedAuto; break;
                default: key.InTangentMode = key.OutTangentMode = AnimationTangentMode.Free; break;
            }
            if (preset == "FreeSmooth") curve.SmoothTangent(index, CurveTangent.Smooth);
            else if (preset == "Flat") key.TangentIn = key.TangentOut = 0;
            else if (preset != "Broken") curve.ApplyTangentModes(index);
        });
    }

    public bool SetSelectedSideTangentMode(bool incoming, AnimationTangentMode mode)
    {
        return EditSelectedCurveKey((curve, index) =>
        { var key = curve.Keys[index]; if (incoming) key.InTangentMode = mode; else key.OutTangentMode = mode; curve.ApplyTangentModes(index); });
    }

    public bool SetSelectedWeighted(bool incoming, bool on)
    {
        return EditSelectedCurveKey((curve, index) =>
        {
            var key = curve.Keys[index]; var bit = incoming ? AnimationWeightedMode.In : AnimationWeightedMode.Out;
            if (on) key.WeightedMode |= bit; else key.WeightedMode &= ~bit;
        });
    }

    private bool EditSelectedCurveKey(Action<AnimationCurve, int> mutation)
    {
        if (!CanEditCurve || !TrySelectedDisplayedCurve(out var binding, out int index) || binding.Boolean) return false;
        return EditCurves(new[] { binding }, "Edit Curve Tangent", () => mutation(binding.Curve, index));
    }

    private object? _curveMenuToken;
    private void OpenCurveContextMenu(Paper paper)
    {
        if (!_showCurves || _model.Clip is not { IsDisposed: false } clip) return;
        if (!_curveOverlayAll && CanEditCurve && TrySelectedDisplayedCurve(out var binding, out _) && !binding.Boolean)
        { OpenTangentContextMenu(paper); return; }
        EnsureCurveBindings();
        var root = _model.Root; int epoch = _curveContextEpoch, revision = CurveContextRevision;
        var token = new object(); _curveMenuToken = token;
        Action Guard(Action action) => () =>
        {
            EnsureCurveBindings();
            if (ReferenceEquals(_curveMenuToken, token) && ContextMenu.IsDispatchingFor(token)
                && _showCurves && ReferenceEquals(_model.Clip, clip) && !clip.IsDisposed
                && ReferenceEquals(_model.Root, root) && root is not { IsDisposed: true }
                && epoch == _curveContextEpoch && revision == CurveContextRevision) action();
        };
        ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
        {
            b.Item("Frame Selected", Guard(() => _model.FrameSelection()), enabled: _model.HasKeyframeSelection);
            b.Item("Frame All", Guard(() => _model.FrameAll()));
            b.Separator();
            b.Item("All Channels", Guard(() => CurveOverlayAll = !CurveOverlayAll), on: _curveOverlayAll);
        });
    }

    private void OpenTangentContextMenu(Paper paper)
    {
        if (!CanEditCurve || !TrySelectedDisplayedCurve(out var binding, out int index) || binding.Boolean) return;
        var target = CaptureCurveTarget(binding, index);
        var token = new object(); _curveMenuToken = token;
        Action Guard(Action action) => () =>
        { if (ReferenceEquals(_curveMenuToken, token) && ContextMenu.IsDispatchingFor(token) && ValidateCurveTarget(target, out _)) action(); };
        ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
        {
            b.Item("Auto", Guard(() => ApplyTangentPreset("Auto")));
            b.Item("Clamped Auto", Guard(() => ApplyTangentPreset("ClampedAuto")));
            b.Item("Free Smooth", Guard(() => ApplyTangentPreset("FreeSmooth")));
            b.Item("Flat", Guard(() => ApplyTangentPreset("Flat")));
            b.Item("Broken", Guard(() => ApplyTangentPreset("Broken")));
            b.Separator();
            b.Item("Left Free", Guard(() => SetSelectedSideTangentMode(true, AnimationTangentMode.Free)));
            b.Item("Left Linear", Guard(() => SetSelectedSideTangentMode(true, AnimationTangentMode.Linear)));
            b.Item("Left Constant", Guard(() => SetSelectedSideTangentMode(true, AnimationTangentMode.Constant)));
            b.Item("Left Weighted", Guard(() => ToggleWeighted(true)));
            b.Separator();
            b.Item("Right Free", Guard(() => SetSelectedSideTangentMode(false, AnimationTangentMode.Free)));
            b.Item("Right Linear", Guard(() => SetSelectedSideTangentMode(false, AnimationTangentMode.Linear)));
            b.Item("Right Constant", Guard(() => SetSelectedSideTangentMode(false, AnimationTangentMode.Constant)));
            b.Item("Right Weighted", Guard(() => ToggleWeighted(false)));
            b.Separator();
            b.Item("Frame Selected", Guard(() => _model.FrameSelection()));
            b.Item("Frame All", Guard(() => _model.FrameAll()));
            b.Item("All Channels", Guard(() => CurveOverlayAll = !CurveOverlayAll), on: _curveOverlayAll);
        });
    }

    private void ToggleWeighted(bool incoming)
    {
        if (!TrySelectedDisplayedCurve(out var binding, out int idx)) return;
        var curve = binding.Curve;
        KeyFrame key = curve.Keys[idx];
        bool on = incoming
            ? (key.WeightedMode & AnimationWeightedMode.In) == 0
            : (key.WeightedMode & AnimationWeightedMode.Out) == 0;
        SetSelectedWeighted(incoming, on);
    }

    private void DrawSelectedTangentHandles(Canvas canvas, Float2 origin, float width,
        float curveAreaY, float curveAreaH, float minVal, double range)
    {
        if (!TrySelectedDisplayedCurve(out var binding, out int idx) || binding.Boolean)
            return;
        var curve = binding.Curve;
        KeyFrame key = curve.Keys[idx];
        float kx = origin.X + _model.TimeToScreenX(key.Position, width);
        float ky = curveAreaY + curveAreaH - (float)(((double)key.Value - minVal) / range * curveAreaH);
        float tToX = _model.TimePixelSpan(width) / Math.Max(1e-4f, _model.ViewEndTime - _model.ViewStartTime);
        double vToY = curveAreaH / range;

        canvas.SetStrokeColor(AnimationEditorChrome.Playhead32);
        canvas.SetStrokeWidth(1.25f);
        if (idx > 0)
        {
            float w = (key.WeightedMode & AnimationWeightedMode.In) != 0 ? key.InWeight : KeyFrame.DefaultWeight;
            var (hx, hy) = TangentHandlePos(kx, ky, key.TangentIn, -1f, tToX, vToY, w);
            canvas.BeginPath();
            canvas.MoveTo(kx, ky);
            canvas.LineTo(hx, hy);
            canvas.Stroke();
            canvas.CircleFilled(hx, hy, 3.5f, AnimationEditorChrome.Playhead32);
        }
        if (idx < curve.Keys.Count - 1)
        {
            float w = (key.WeightedMode & AnimationWeightedMode.Out) != 0 ? key.OutWeight : KeyFrame.DefaultWeight;
            var (hx, hy) = TangentHandlePos(kx, ky, key.TangentOut, 1f, tToX, vToY, w);
            canvas.BeginPath();
            canvas.MoveTo(kx, ky);
            canvas.LineTo(hx, hy);
            canvas.Stroke();
            canvas.CircleFilled(hx, hy, 3.5f, AnimationEditorChrome.Playhead32);
        }
    }

    private static (float x, float y) TangentHandlePos(float kx, float ky, float tangent, float dir,
        float tToX, double vToY, float weight)
    {
        float len = TangentHandleLen * (weight / KeyFrame.DefaultWeight);
        if (len < 12f) len = 12f;
        float dx = dir * len;
        if (float.IsInfinity(tangent)) return (kx, ky - Math.Sign(tangent) * dir * len);
        double dy = -tangent * dir * (len / Math.Max(1e-4f, tToX)) * vToY;
        double mag = Math.Sqrt((double)dx * dx + dy * dy);
        if (mag > 0) { dx = (float)(dx / mag * len); dy = dy / mag * len; }
        return (kx + dx, ky + (float)dy);
    }

    private bool TryBeginTangentDrag(float relX, float relY, float width, float height)
    {
        _draggingTangent = 0;
        if (!CanEditCurve || !TrySelectedDisplayedCurve(out var binding, out int idx) || binding.Boolean)
            return false;
        var curve = binding.Curve;
        CurveValueRange(out float minVal, out float maxVal);
        double range = (double)maxVal - minVal;
        float areaH = CurvePlotHeight(height);
        KeyFrame key = curve.Keys[idx];
        float kx = _model.TimeToScreenX(key.Position, width);
        float ky = CurvePlotInset(height) + areaH - (float)(((double)key.Value - minVal) / range * areaH);
        float tToX = _model.TimePixelSpan(width) / Math.Max(1e-4f, _model.ViewEndTime - _model.ViewStartTime);
        double vToY = areaH / range;
        float hit2 = TangentHandleHit * TangentHandleHit;
        if (idx > 0)
        {
            float w = (key.WeightedMode & AnimationWeightedMode.In) != 0 ? key.InWeight : KeyFrame.DefaultWeight;
            var (hx, hy) = TangentHandlePos(kx, ky, key.TangentIn, -1f, tToX, vToY, w);
            float dx = hx - relX, dy = hy - relY;
            if (dx * dx + dy * dy <= hit2) { _ = new CurveDragSession(this, CaptureCurveTarget(binding, idx), minVal, maxVal); _draggingTangent = -1; return true; }
        }
        if (idx < curve.Keys.Count - 1)
        {
            float w = (key.WeightedMode & AnimationWeightedMode.Out) != 0 ? key.OutWeight : KeyFrame.DefaultWeight;
            var (hx, hy) = TangentHandlePos(kx, ky, key.TangentOut, 1f, tToX, vToY, w);
            float dx = hx - relX, dy = hy - relY;
            if (dx * dx + dy * dy <= hit2) { _ = new CurveDragSession(this, CaptureCurveTarget(binding, idx), minVal, maxVal); _draggingTangent = 1; return true; }
        }
        return false;
    }

    private void HandleTangentDragging(float relX, float relY, float width, float height)
    {
        var session = _curveDragSession;
        if (_draggingTangent == 0 || session == null) return;
        if (!ValidateCurveTarget(session.Target, out int idx)) { CompleteCurveDrag(); return; }
        var curve = session.Target.Binding.Curve;
        float minVal = session.Min, maxVal = session.Max;
        double range = (double)maxVal - minVal;
        float areaH = CurvePlotHeight(height);
        KeyFrame key = curve.Keys[idx];
        float kx = _model.TimeToScreenX(key.Position, width);
        float ky = CurvePlotInset(height) + areaH - (float)(((double)key.Value - minVal) / range * areaH);
        float tToX = _model.TimePixelSpan(width) / Math.Max(1e-4f, _model.ViewEndTime - _model.ViewStartTime);
        double vToY = areaH / range;
        float dir = _draggingTangent;
        float dx = relX - kx;
        float dy = relY - ky;
        float handleDt = dir * dx / Math.Max(1e-4f, tToX);
        double handleDv = -dy / vToY;
        if (MathF.Abs(handleDt) < 1e-4f) return;
        float tangent = (float)(handleDv / handleDt);
        float pixLen = MathF.Sqrt(dx * dx + dy * dy);
        float weight = (pixLen / TangentHandleLen) * KeyFrame.DefaultWeight;
        bool incoming = _draggingTangent < 0;
        bool weighted = incoming
            ? (key.WeightedMode & AnimationWeightedMode.In) != 0
            : (key.WeightedMode & AnimationWeightedMode.Out) != 0;
        if (!float.IsFinite(tangent) || !float.IsFinite(weight)) return;
        session.Apply(index =>
        {
            var targetKey = curve.Keys[index];
            if (incoming) { targetKey.InTangentMode = AnimationTangentMode.Free; targetKey.TangentIn = tangent; if (weighted) targetKey.InWeight = Math.Clamp(weight, .01f, 1); }
            else { targetKey.OutTangentMode = AnimationTangentMode.Free; targetKey.TangentOut = tangent; if (weighted) targetKey.OutWeight = Math.Clamp(weight, .01f, 1); }
        });
    }

    private void SampleCurve(Canvas canvas, AnimationCurve curve, Float2 origin, float width,
        float curveAreaY, float curveAreaH, float minVal, double range, bool boolean = false)
    {
        canvas.BeginPath();
        int steps = Math.Max(8, (int)width);
        bool first = true;
        float t0 = _model.ScreenXToTime(0, width);
        float t1 = _model.ScreenXToTime(width, width);
        if (curve.Keys.Count > 0)
        {
            float k0 = curve.Keys[0].Position;
            float k1 = curve.Keys[curve.Keys.Count - 1].Position;
            if (t0 < k0) t0 = k0;
            if (t1 > k1) t1 = k1;
        }
        float span = t1 - t0;
        if (span <= 1e-6f) return;
        for (int i = 0; i <= steps; i++)
        {
            float t = t0 + span * i / steps;
            float v = curve.Evaluate(t);
            if (boolean) v = AnimationScalarBinding.DisplayValue(v);
            if (!float.IsFinite(v)) { first = true; continue; }
            float x = origin.X + _model.TimeToScreenX(t, width);
            float y = curveAreaY + curveAreaH - (float)(((double)v - minVal) / range * curveAreaH);
            if (first) { canvas.MoveTo(x, y); first = false; }
            else canvas.LineTo(x, y);
        }
        canvas.Stroke();
    }
}
