using System;

using Spine;

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Spine38;

public enum SkeletonUtilityBoneMode
{
    Follow = 0,
    Override = 1,
}

/// <summary>
/// Synchronizes a GameObject <see cref="Transform"/> with one Spine 3.8 <see cref="Bone"/> in either
/// <see cref="SkeletonUtilityBoneMode.Follow"/> (bone → Transform) or
/// <see cref="SkeletonUtilityBoneMode.Override"/> (Transform → bone) mode.
/// </summary>
[AddComponentMenu("Spine 3.8/Skeleton Utility Bone")]
public sealed class SkeletonUtilityBone : MonoBehaviour
{
    public enum UpdatePhase
    {
        Local = 0,
        World = 1,
    }

    public SkeletonUtility? Utility;
    public string BoneName = "";
    public SkeletonUtilityBoneMode Mode = SkeletonUtilityBoneMode.Follow;
    public bool Position = true;
    public bool Rotation = true;
    public bool Scale = true;
    public float OverrideAlpha = 1f;

    [NonSerialized] private Bone? _bone;

    public Bone? Bone => _bone;

    public void SetBone(Bone? bone)
    {
        _bone = bone;
        if (bone != null)
            BoneName = bone.Data.Name;
    }

    public bool ResolveBone(Skeleton skeleton)
    {
        if (string.IsNullOrEmpty(BoneName))
            return false;
        _bone = skeleton.FindBone(BoneName);
        return _bone != null;
    }

    public void DoUpdate(UpdatePhase phase)
    {
        if (_bone == null)
        {
            Skeleton? skel = Utility?.SkeletonRenderer?.Skeleton;
            if (skel != null)
                ResolveBone(skel);
            if (_bone == null)
                return;
        }

        Transform tf = Transform;
        if (Mode == SkeletonUtilityBoneMode.Follow && phase == UpdatePhase.World)
        {
            if (Position)
                tf.LocalPosition = new Float3(_bone.X, _bone.Y, tf.LocalPosition.Z);
            if (Rotation)
                tf.LocalEulerAngles = new Float3(tf.LocalEulerAngles.X, tf.LocalEulerAngles.Y, _bone.Rotation);
            if (Scale)
                tf.LocalScale = new Float3(_bone.ScaleX, _bone.ScaleY, 1f);
        }
        else if (Mode == SkeletonUtilityBoneMode.Override && phase == UpdatePhase.Local)
        {
            float alpha = Math.Clamp(OverrideAlpha, 0f, 1f);
            if (Position)
            {
                Float3 lp = tf.LocalPosition;
                _bone.X = _bone.X + (lp.X - _bone.X) * alpha;
                _bone.Y = _bone.Y + (lp.Y - _bone.Y) * alpha;
            }
            if (Rotation)
            {
                float targetRot = tf.LocalEulerAngles.Z;
                _bone.Rotation = _bone.Rotation + (targetRot - _bone.Rotation) * alpha;
            }
            if (Scale)
            {
                Float3 ls = tf.LocalScale;
                _bone.ScaleX = _bone.ScaleX + (ls.X - _bone.ScaleX) * alpha;
                _bone.ScaleY = _bone.ScaleY + (ls.Y - _bone.ScaleY) * alpha;
            }
        }
    }
}
