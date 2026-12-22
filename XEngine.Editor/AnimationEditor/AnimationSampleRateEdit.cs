using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Animation.Humanoid;
using XEngine.Runtime;

namespace XEngine.Editor.AnimationEditor;

/// <summary>A complete, gesture-scoped sample-rate edit. Asset FrameRate itself remains metadata.</summary>
internal sealed class AnimationSampleRateEdit
{
    private readonly record struct Track(object Owner, string Path, string Type, string Property,
        int Bone, int Channel, AnimationCurve?[] Curves);
    private sealed record State(float Rate, float Duration, float DurationInTicks,
        KeyFrame[][] Keys, AnimationClipEvent[] Events);
    private readonly WeakReference<AnimationClip> _clip;
    private readonly Track[] _bones, _generic, _shapes, _muscles;
    private readonly AnimationCurve[] _curves;
    private readonly State _before, _after;
    private readonly float _ticksPerSecond;
    internal float BeforeTime { get; }
    internal float AfterTime { get; }
    internal int RetimedCurveCount => _curves.Length;

    private AnimationSampleRateEdit(AnimationClip clip, Track[] bones, Track[] generic,
        Track[] shapes, Track[] muscles, AnimationCurve[] curves, State before, State after, float time, float afterTime)
    {
        _clip = new(clip); _bones = bones; _generic = generic; _shapes = shapes; _muscles = muscles;
        _curves = curves; _before = before; _after = after; _ticksPerSecond = clip.TicksPerSecond;
        BeforeTime = time; AfterTime = afterTime;
    }

    internal static bool TryCreate(AnimationClip clip, float rate, float time, out AnimationSampleRateEdit? edit)
    {
        edit = null;
        if (clip.IsDisposed || AnimationWindowBinding.IsReadOnlyClip(clip) || !float.IsFinite(rate)
            || rate <= 0 || rate > 10000 || rate == clip.FrameRate) return false;
        float oldRate = AnimationFrameTime.Rate(clip);
        if (!Map(time, oldRate, rate, out float afterTime) || !Map(clip.Duration, oldRate, rate, out float duration)) return false;
        var curves = new List<AnimationCurve>(); var seen = new HashSet<AnimationCurve>(ReferenceEqualityComparer.Instance);
        void Add(AnimationCurve? c) { if (c != null && seen.Add(c)) curves.Add(c); }
        var bones = new Track[clip.Bones.Count]; var generic = new Track[clip.GenericCurves.Count];
        var shapes = new Track[clip.BlendShapes.Count]; var muscles = new Track[clip.MuscleCurves.Count];
        for (int i = 0; i < bones.Length; i++)
        {
            var b = clip.Bones[i]; var slots = new AnimationCurve?[10];
            for (int c = 0; c < slots.Length; c++) { slots[c] = BoneCurve(b, c); Add(slots[c]); }
            bones[i] = new(b, b.BoneName, "", "", 0, 0, slots);
        }
        for (int i = 0; i < generic.Length; i++)
        {
            var t = clip.GenericCurves[i]; Add(t.Curve);
            generic[i] = new(t, t.Path, t.TypeName, t.Property, 0, 0, new[] { t.Curve });
        }
        for (int i = 0; i < shapes.Length; i++)
        {
            var t = clip.BlendShapes[i]; Add(t.Weight);
            shapes[i] = new(t, t.Path, "", t.ShapeName, 0, 0, new[] { t.Weight });
        }
        for (int i = 0; i < muscles.Length; i++)
        {
            var t = clip.MuscleCurves[i]; Add(t.Curve);
            muscles[i] = new(t, "", "", "", (int)t.Bone, t.Channel, new[] { t.Curve });
        }
        var beforeKeys = new KeyFrame[curves.Count][]; var afterKeys = new KeyFrame[curves.Count][];
        for (int i = 0; i < curves.Count; i++)
        {
            var keys = curves[i].Keys; beforeKeys[i] = new KeyFrame[keys.Count]; afterKeys[i] = new KeyFrame[keys.Count];
            for (int k = 0; k < keys.Count; k++)
            {
                if (!Map(keys[k].Position, oldRate, rate, out float position)) return false;
                beforeKeys[i][k] = keys[k].WithPosition(keys[k].Position); afterKeys[i][k] = keys[k].WithPosition(position);
                duration = Math.Max(duration, position);
            }
            // Unity SaveCurves calls UpdateTangentsFromMode before writing. Construct an
            // empty temporary curve: the nonempty constructor would smooth Free tangents.
            var staged = new AnimationCurve(Array.Empty<KeyFrame>());
            for (int k = 0; k < afterKeys[i].Length; k++) staged.Keys.Add(afterKeys[i][k]);
            staged.RecalculateNonFreeTangents();
        }
        var beforeEvents = clip.Events.ToArray(); var afterEvents = (AnimationClipEvent[])beforeEvents.Clone();
        for (int i = 0; i < afterEvents.Length; i++)
        {
            if (!Map(afterEvents[i].Time, oldRate, rate, out float position)) return false;
            afterEvents[i].Time = position; duration = Math.Max(duration, position);
        }
        // XEngine stores an explicit duration and optional tick extent rather than deriving
        // clip.length from the last curve. Preserve that authored endpoint in frame space.
        double tickExtent = clip.DurationInTicks > 0 ? (double)duration * clip.TicksPerSecond : 0;
        if (!double.IsFinite(tickExtent) || tickExtent < 0 || tickExtent > float.MaxValue) return false;
        var before = new State(clip.FrameRate, clip.Duration, clip.DurationInTicks, beforeKeys, beforeEvents);
        var after = new State(rate, duration, (float)tickExtent, afterKeys, afterEvents);
        edit = new(clip, bones, generic, shapes, muscles, curves.ToArray(), before, after, time, afterTime);
        return true;
    }

    private static bool Map(float time, float oldRate, float newRate, out float result)
    {
        result = 0;
        if (!float.IsFinite(time)) return false;
        // Match AnimationKeyTime's float multiplication before Mathf.RoundToInt.
        double frame = Math.Round((double)(Math.Max(0f, time) * oldRate));
        double seconds = frame / newRate;
        if (frame > int.MaxValue || !double.IsFinite(seconds) || seconds > float.MaxValue) return false;
        result = (float)seconds;
        return true;
    }

    internal bool Apply(bool forward)
    {
        if (!_clip.TryGetTarget(out var clip) || clip.IsDisposed || Application.IsPlaying
            || AnimationWindowBinding.IsReadOnlyClip(clip) || !OwnedBy(clip)) return false;
        var expected = forward ? _before : _after; var state = forward ? _after : _before;
        if (clip.FrameRate != expected.Rate || clip.Duration != expected.Duration
            || clip.DurationInTicks != expected.DurationInTicks || clip.TicksPerSecond != _ticksPerSecond
            || clip.Events.Count != expected.Events.Length) return false;
        for (int i = 0; i < _curves.Length; i++)
        {
            var keys = _curves[i].Keys; var values = expected.Keys[i]; if (keys.Count != values.Length) return false;
            for (int k = 0; k < values.Length; k++) if (!SameKey(keys[k], values[k])) return false;
        }
        for (int i = 0; i < expected.Events.Length; i++) if (!clip.Events[i].Equals(expected.Events[i])) return false;
        for (int i = 0; i < _curves.Length; i++)
        {
            var keys = _curves[i].Keys; keys.Clear();
            for (int k = 0; k < state.Keys[i].Length; k++) keys.Add(state.Keys[i][k].WithPosition(state.Keys[i][k].Position));
        }
        clip.Events.Clear(); clip.Events.AddRange(state.Events);
        clip.FrameRate = state.Rate; clip.Duration = state.Duration; clip.DurationInTicks = state.DurationInTicks;
        return true;
    }

    private bool OwnedBy(AnimationClip clip)
    {
        if (clip.Bones.Count != _bones.Length || clip.GenericCurves.Count != _generic.Length
            || clip.BlendShapes.Count != _shapes.Length || clip.MuscleCurves.Count != _muscles.Length) return false;
        for (int i = 0; i < _bones.Length; i++)
        {
            var b = clip.Bones[i]; var t = _bones[i]; if (!ReferenceEquals(b, t.Owner) || b.BoneName != t.Path) return false;
            for (int c = 0; c < 10; c++) if (!ReferenceEquals(BoneCurve(b, c), t.Curves[c])) return false;
        }
        for (int i = 0; i < _generic.Length; i++)
        {
            var b = clip.GenericCurves[i]; var t = _generic[i];
            if (!ReferenceEquals(b, t.Owner) || b.Path != t.Path || b.TypeName != t.Type || b.Property != t.Property || !ReferenceEquals(b.Curve, t.Curves[0])) return false;
        }
        for (int i = 0; i < _shapes.Length; i++)
        {
            var b = clip.BlendShapes[i]; var t = _shapes[i];
            if (!ReferenceEquals(b, t.Owner) || b.Path != t.Path || b.ShapeName != t.Property || !ReferenceEquals(b.Weight, t.Curves[0])) return false;
        }
        for (int i = 0; i < _muscles.Length; i++)
        {
            var b = clip.MuscleCurves[i]; var t = _muscles[i];
            if (!ReferenceEquals(b, t.Owner) || (int)b.Bone != t.Bone || b.Channel != t.Channel || !ReferenceEquals(b.Curve, t.Curves[0])) return false;
        }
        return true;
    }

    private static bool SameKey(KeyFrame a, KeyFrame b) => a.Position.Equals(b.Position) && a.Value.Equals(b.Value)
        && a.TangentIn.Equals(b.TangentIn) && a.TangentOut.Equals(b.TangentOut) && a.Continuity == b.Continuity
        && a.InTangentMode == b.InTangentMode && a.OutTangentMode == b.OutTangentMode && a.WeightedMode == b.WeightedMode
        && a.InWeight.Equals(b.InWeight) && a.OutWeight.Equals(b.OutWeight);

    private static AnimationCurve? BoneCurve(AnimationClip.AnimBone b, int c) => c switch
    {
        0 => b.PosX, 1 => b.PosY, 2 => b.PosZ, 3 => b.RotX, 4 => b.RotY, 5 => b.RotZ,
        6 => b.RotW, 7 => b.ScaleX, 8 => b.ScaleY, _ => b.ScaleZ
    };
}
