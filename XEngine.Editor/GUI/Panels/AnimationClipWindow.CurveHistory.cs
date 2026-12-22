using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private sealed record CurveState(CurveBinding Binding, KeyFrame[] Keys);
    private sealed record CurvesState(CurveState[] Curves, float Duration);
    private CurveDragSession? _curveDragSession;

    private static KeyFrame[] CopyCurveKeys(AnimationCurve curve)
    {
        var keys = new KeyFrame[curve.Keys.Count];
        for (int i = 0; i < keys.Length; i++) keys[i] = curve.Keys[i].WithPosition(curve.Keys[i].Position);
        return keys;
    }

    private static CurvesState CaptureCurves(AnimationClip clip, IReadOnlyList<CurveBinding> bindings)
    {
        var curves = new CurveState[bindings.Count];
        for (int i = 0; i < curves.Length; i++) curves[i] = new(bindings[i], CopyCurveKeys(bindings[i].Curve));
        return new(curves, clip.Duration);
    }

    private static bool SameKeys(AnimationCurve curve, KeyFrame[] keys)
    {
        if (curve.Keys.Count != keys.Length) return false;
        for (int i = 0; i < keys.Length; i++) if (curve.Keys[i] != keys[i]) return false;
        return true;
    }

    private void RegisterCurveChange(AnimationClip clip, CurvesState before, CurvesState after, string description)
    {
        bool changed = before.Duration != after.Duration;
        for (int i = 0; i < before.Curves.Length && !changed; i++)
            changed = !SameKeys(after.Curves[i].Binding.Curve, before.Curves[i].Keys);
        if (!changed) return;
        var clipRef = new WeakReference<AnimationClip>(clip); var windowRef = new WeakReference<AnimationClipWindow>(this);
        Undo.RegisterAssetAction(description,
            () => RestoreCurves(clipRef, windowRef, after, before),
            () => RestoreCurves(clipRef, windowRef, before, after));
    }

    private static void RestoreCurves(WeakReference<AnimationClip> clipRef, WeakReference<AnimationClipWindow> windowRef,
        CurvesState expected, CurvesState state)
    {
        if (!clipRef.TryGetTarget(out var clip) || clip.IsDisposed || AnimationWindowBinding.IsReadOnlyClip(clip)) return;
        var scratch = new AnimationCurve?[4];
        // A replaced binding or an external edit must not be overwritten by an old history record.
        for (int i = 0; i < expected.Curves.Length; i++)
        {
            var item = expected.Curves[i];
            if (!BindingStillExists(clip, item.Binding, scratch) || !SameKeys(item.Binding.Curve, item.Keys)) return;
        }
        for (int i = 0; i < state.Curves.Length; i++)
        {
            var item = state.Curves[i]; item.Binding.Curve.Keys.Clear();
            for (int k = 0; k < item.Keys.Length; k++) item.Binding.Curve.Keys.Add(item.Keys[k].WithPosition(item.Keys[k].Position));
        }
        if (clip.Duration == expected.Duration) clip.Duration = Math.Max(state.Duration, LastCurveTime(clip));
        if (windowRef.TryGetTarget(out var window) && ReferenceEquals(window._model.Clip, clip))
        { window._model.ClearKeyframeSelection(); window._model.BumpContent(); window._model.BumpVisual(); }
    }

    private static float LastCurveTime(AnimationClip clip)
    {
        float end = 0; var scratch = new AnimationCurve?[4];
        static float Last(AnimationCurve? curve) => curve is { } c && c.Keys.Count > 0 ? c.Keys[c.Keys.Count - 1].Position : 0;
        for (int i = 0; i < clip.Bones.Count; i++)
            for (int ch = 0; ch < 3; ch++)
            {
                int n = AnimationClipEditorModel.FillCurves(clip.Bones[i], (AnimationClipEditorModel.Channel)ch, scratch);
                for (int c = 0; c < n; c++) end = Math.Max(end, Last(scratch[c]));
            }
        for (int i = 0; i < clip.GenericCurves.Count; i++) end = Math.Max(end, Last(clip.GenericCurves[i].Curve));
        for (int i = 0; i < clip.BlendShapes.Count; i++) end = Math.Max(end, Last(clip.BlendShapes[i].Weight));
        for (int i = 0; i < clip.Events.Count; i++) end = Math.Max(end, clip.Events[i].Time);
        return end;
    }

    private bool EditCurves(IReadOnlyList<CurveBinding> bindings, string description, Action mutation)
    {
        CompleteCurveDrag(); CompleteSheetQueryDrag();
        if (!CanEditCurve || bindings.Count == 0) return false;
        var clip = _model.Clip!;
        for (int i = 0; i < bindings.Count; i++)
            if (!IsKeyOperationBinding(bindings[i]) || !BindingStillExists(clip, bindings[i])) return false;
        var before = CaptureCurves(clip, bindings);
        mutation(); _model.BumpContent(); _model.BumpVisual();
        RegisterCurveChange(clip, before, CaptureCurves(clip, bindings), description);
        return true;
    }

    private void CompleteCurveDrag() => _curveDragSession?.Complete(cancel: false);

    private sealed class CurveDragSession : ITextInputEditSession
    {
        private AnimationClipWindow? _owner;
        private CurvesState? _before;
        internal CurveTarget Target;
        private readonly CurveBinding[] _binding;
        internal readonly float Min, Max;
        internal CurveDragSession(AnimationClipWindow owner, CurveTarget target, float min = 0, float max = 1)
        {
            owner.CompleteCurveDrag(); _owner = owner; Target = target; _binding = new[] { target.Binding };
            Min = min; Max = max; owner._curveDragSession = this; Undo.TrackAssetEdit(this);
        }
        internal bool Apply(Action<int> mutation)
        {
            var owner = _owner;
            if (owner == null) return false;
            if (!owner.ValidateCurveTarget(Target, out int index)) { Complete(false); return false; }
            _before ??= CaptureCurves(Target.Clip, _binding);
            mutation(index); owner._model.BumpContent(); owner._model.BumpVisual(); return true;
        }
        public void Apply(Action mutation) => Apply(_ => mutation());
        public void Complete(bool cancel)
        {
            var owner = _owner; if (owner == null) return; _owner = null;
            Undo.UntrackAssetEdit(this);
            if (ReferenceEquals(owner._curveDragSession, this)) owner._curveDragSession = null;
            owner._draggingKey = false; owner._draggingTangent = 0;
            if (_before == null || Target.Clip.IsDisposed) return;
            var after = CaptureCurves(Target.Clip, _binding);
            if (cancel) RestoreCurves(new(Target.Clip), new(owner), after, _before);
            else owner.RegisterCurveChange(Target.Clip, _before, after, "Edit Animation Curve");
            _before = null;
        }
    }
}
