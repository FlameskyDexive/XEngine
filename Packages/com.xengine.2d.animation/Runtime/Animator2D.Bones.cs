// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.Runtime;

public sealed partial class Animator2D
{
    private readonly record struct BoneBinding(Bone2D Target, AnimationClip.AnimBone Track);
    private readonly Dictionary<AnimationClip, BoneBinding[]> _boneCache = new();
    private BoneBinding[] _bones = [];

    // Bind on selection, never while advancing. A shared clip must not retain a scene's transforms.
    private BoneBinding[] BindBones(AnimationClip clip)
    {
        if (clip.Bones.Count == 0) return [];
        if (_boneCache.TryGetValue(clip, out var cached)) return cached;
        var bound = new List<BoneBinding>(clip.Bones.Count);
        for (int i = 0; i < clip.Bones.Count; ++i)
        {
            var track = clip.Bones[i];
            // Empty paths refer to the actor, not a joint. Never overwrite motion or physics.
            if (string.IsNullOrEmpty(track.BoneName)) continue;
            var node = Transform.Find(track.BoneName);
            if (node?.GameObject.GetComponent<Bone2D>() is { } bone) bound.Add(new(bone, track));
        }
        return _boneCache[clip] = bound.ToArray();
    }

    /// <summary>Sample skeleton gizmos synchronously, restoring every bound pose even on failure.</summary>
    public int PreviewBones(AnimationClip clip, float seconds, System.Action draw)
    {
        var previous = _bones;
        var bindings = BindBones(clip);
        var poses = new (Float3 Position, Quaternion Rotation, Float3 Scale)[bindings.Length];
        for (int i = 0; i < bindings.Length; i++)
        {
            var t = bindings[i].Target.Transform;
            poses[i] = (t.LocalPosition, t.LocalRotation, t.LocalScale);
        }
        try
        {
            _bones = bindings;
            SampleBonesAt(seconds);
            for (int i = 0; i < bindings.Length; i++)
            {
                var bone = bindings[i].Target;
                Debug.DrawLine(bone.Transform.Position, bone.Transform.TransformPoint(Float3.UnitX * bone.Length), Color.Green);
            }
            draw();
            return bindings.Length;
        }
        finally
        {
            _bones = previous;
            for (int i = bindings.Length - 1; i >= 0; i--)
            {
                if (bindings[i].Target.IsDisposed) continue;
                var t = bindings[i].Target.Transform;
                (t.LocalPosition, t.LocalRotation, t.LocalScale) = poses[i];
            }
        }
    }

    [HotPath]
    private void SampleBones() => SampleBonesAt(_player.Position);

    private void SampleBonesAt(float time)
    {
        for (int i = 0; i < _bones.Length; ++i)
        {
            var (bone, track) = _bones[i];
            if (bone.IsDisposed) continue;
            var t = bone.Transform;
            if (track.PosX != null || track.PosY != null || track.PosZ != null)
                t.LocalPosition = Sample(track.PosX, track.PosY, track.PosZ, t.LocalPosition, time);
            if (track.RotX != null && track.RotY != null && track.RotZ != null && track.RotW != null)
                t.LocalRotation = track.EvaluateRotationAt(time);
            if (track.ScaleX != null || track.ScaleY != null || track.ScaleZ != null)
                t.LocalScale = Sample(track.ScaleX, track.ScaleY, track.ScaleZ, t.LocalScale, time);
        }
    }

    private static Float3 Sample(AnimationCurve? x, AnimationCurve? y, AnimationCurve? z, Float3 fallback, float time)
        => new(x?.Evaluate(time) ?? fallback.X, y?.Evaluate(time) ?? fallback.Y, z?.Evaluate(time) ?? fallback.Z);
}
