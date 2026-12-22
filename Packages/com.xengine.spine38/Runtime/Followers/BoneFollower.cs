using System;

using Spine;

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>
/// Copies a Spine bone's world pose onto this GameObject in exact lockstep with
/// <see cref="SkeletonAnimation.UpdateWorld"/> (or <see cref="LateUpdate"/> fallback).
/// </summary>
[AddComponentMenu("Spine 3.8/Bone Follower")]
public class BoneFollower : MonoBehaviour
{
    public SkeletonRenderer? SkeletonRenderer;
    public string BoneName = "";
    public bool FollowXYPosition = true;
    public bool FollowZPosition = false;
    public bool FollowBoneRotation = true;
    public bool FollowLocalScale = false;
    public bool FollowSkeletonFlip = true;

    [NonSerialized] private Bone? _bone;
    [NonSerialized] private SkeletonAnimation? _subscribedAnim;
    [NonSerialized] private bool _updatedByHookThisFrame;

    public Bone? Bone => _bone;

    public override void OnEnable()
    {
        Initialize();
    }

    public override void OnDisable()
    {
        Unsubscribe();
    }

    public void Initialize()
    {
        if (SkeletonRenderer == null)
            SkeletonRenderer = GetComponentInParent<SkeletonRenderer>();

        Unsubscribe();
        if (SkeletonRenderer is SkeletonAnimation anim)
        {
            _subscribedAnim = anim;
            _subscribedAnim.UpdateWorld += OnSkeletonUpdateWorld;
        }

        if (!string.IsNullOrEmpty(BoneName))
            _bone = SkeletonRenderer?.Skeleton?.FindBone(BoneName);
    }

    public bool SetBone(string name)
    {
        BoneName = name;
        if (SkeletonRenderer == null)
            SkeletonRenderer = GetComponentInParent<SkeletonRenderer>();
        _bone = SkeletonRenderer?.Skeleton?.FindBone(name);
        return _bone != null;
    }

    public override void LateUpdate()
    {
        if (_updatedByHookThisFrame)
        {
            _updatedByHookThisFrame = false;
            return;
        }

        SyncTransform();
    }

    private void OnSkeletonUpdateWorld(SkeletonAnimation anim)
    {
        SyncTransform();
        _updatedByHookThisFrame = true;
    }

    public void SyncTransform()
    {
        if (SkeletonRenderer == null)
            Initialize();
        if (_bone == null && !string.IsNullOrEmpty(BoneName))
            SetBone(BoneName);
        if (_bone == null || SkeletonRenderer == null)
            return;

        Transform self = Transform;
        Transform skeleton = SkeletonRenderer.Transform;
        bool isDirectChild = ReferenceEquals(self.Parent, skeleton);

        if (FollowXYPosition || FollowZPosition)
        {
            if (isDirectChild)
            {
                Float3 cur = self.LocalPosition;
                float x = FollowXYPosition ? _bone.WorldX : cur.X;
                float y = FollowXYPosition ? _bone.WorldY : cur.Y;
                float z = FollowZPosition ? 0f : cur.Z;
                self.LocalPosition = new Float3(x, y, z);
            }
            else
            {
                Float3 world = skeleton.TransformPoint(new Float3(_bone.WorldX, _bone.WorldY, 0f));
                Float3 cur = self.Position;
                float x = FollowXYPosition ? world.X : cur.X;
                float y = FollowXYPosition ? world.Y : cur.Y;
                float z = FollowZPosition ? world.Z : cur.Z;
                self.Position = new Float3(x, y, z);
            }
        }

        if (FollowBoneRotation)
        {
            float rotZ = _bone.WorldRotationX;
            if (isDirectChild)
            {
                Float3 e = self.LocalEulerAngles;
                self.LocalEulerAngles = new Float3(e.X, e.Y, rotZ);
            }
            else
            {
                Float3 e = self.EulerAngles;
                self.EulerAngles = new Float3(e.X, e.Y, skeleton.EulerAngles.Z + rotZ);
            }
        }

        if (FollowLocalScale)
        {
            self.LocalScale = new Float3(_bone.ScaleX, _bone.ScaleY, 1f);
        }
        else if (FollowSkeletonFlip && SkeletonRenderer.Skeleton is { } skel)
        {
            float sx = MathF.Abs(self.LocalScale.X) * (skel.ScaleX < 0f ? -1f : 1f);
            float sy = MathF.Abs(self.LocalScale.Y) * (skel.ScaleY < 0f ? -1f : 1f);
            self.LocalScale = new Float3(sx, sy, self.LocalScale.Z);
        }
    }

    private void Unsubscribe()
    {
        if (_subscribedAnim != null)
        {
            _subscribedAnim.UpdateWorld -= OnSkeletonUpdateWorld;
            _subscribedAnim = null;
        }
    }
}
