using System;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>Follows a bone on a <see cref="SkeletonGraphic"/> via <see cref="RectTransform"/>.</summary>
[AddComponentMenu("Spine 3.8/Bone Follower Graphic")]
public class BoneFollowerGraphic : UIBehaviour
{
    public SkeletonGraphic? SkeletonGraphic;
    public string BoneName = "";
    public float MeshScale = 1f;
    public bool FollowXYPosition = true;
    public bool FollowZPosition = false;
    public bool FollowBoneRotation = true;
    public bool FollowLocalScale = false;
    public bool FollowSkeletonFlip = true;

    [NonSerialized] private Bone? _bone;
    [NonSerialized] private SkeletonGraphic? _subscribedGraphic;
    [NonSerialized] private bool _updatedByHookThisFrame;

    public Bone? Bone => _bone;

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) { }

    public override void OnEnable()
    {
        base.OnEnable();
        Initialize();
    }

    public override void OnDisable()
    {
        Unsubscribe();
        base.OnDisable();
    }

    public void Initialize()
    {
        if (SkeletonGraphic == null)
            SkeletonGraphic = GetComponentInParent<SkeletonGraphic>();

        Unsubscribe();
        if (SkeletonGraphic != null)
        {
            _subscribedGraphic = SkeletonGraphic;
            _subscribedGraphic.UpdateWorld += OnGraphicUpdateWorld;
        }

        if (!string.IsNullOrEmpty(BoneName))
            _bone = SkeletonGraphic?.Skeleton?.FindBone(BoneName);
    }

    public bool SetBone(string name)
    {
        BoneName = name;
        if (SkeletonGraphic == null)
            SkeletonGraphic = GetComponentInParent<SkeletonGraphic>();
        _bone = SkeletonGraphic?.Skeleton?.FindBone(name);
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

    private void OnGraphicUpdateWorld(SkeletonGraphic graphic)
    {
        SyncTransform();
        _updatedByHookThisFrame = true;
    }

    public void SyncTransform()
    {
        if (SkeletonGraphic == null)
            Initialize();
        if (_bone == null && !string.IsNullOrEmpty(BoneName))
            SetBone(BoneName);
        if (_bone == null || SkeletonGraphic == null)
            return;

        RectTransform? rt = GameObject.RectTransform;
        if (rt == null)
            return;

        float scale = MeshScale > 0f ? MeshScale : SkeletonGraphic.MeshScale;
        if (FollowXYPosition)
        {
            Float2 pivotOffset = SkeletonGraphic.LastPivotOffset;
            rt.AnchoredPosition = new Float2(
                _bone.WorldX * scale + pivotOffset.X,
                _bone.WorldY * scale + pivotOffset.Y);
        }

        if (FollowZPosition)
        {
            Float3 lp = Transform.LocalPosition;
            Transform.LocalPosition = new Float3(lp.X, lp.Y, 0f);
        }

        if (FollowBoneRotation)
        {
            Float3 e = Transform.LocalEulerAngles;
            Transform.LocalEulerAngles = new Float3(e.X, e.Y, _bone.WorldRotationX);
        }

        if (FollowLocalScale)
        {
            Transform.LocalScale = new Float3(_bone.ScaleX, _bone.ScaleY, 1f);
        }
        else if (FollowSkeletonFlip && SkeletonGraphic.Skeleton is { } skel)
        {
            float sx = MathF.Abs(Transform.LocalScale.X) * (skel.ScaleX < 0f ? -1f : 1f);
            float sy = MathF.Abs(Transform.LocalScale.Y) * (skel.ScaleY < 0f ? -1f : 1f);
            Transform.LocalScale = new Float3(sx, sy, Transform.LocalScale.Z);
        }
    }

    private void Unsubscribe()
    {
        if (_subscribedGraphic != null)
        {
            _subscribedGraphic.UpdateWorld -= OnGraphicUpdateWorld;
            _subscribedGraphic = null;
        }
    }
}
