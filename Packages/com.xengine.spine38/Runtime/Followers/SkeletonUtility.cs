using System;
using System.Collections.Generic;

using Spine;

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>
/// Manages a GameObject Transform hierarchy synchronized with a Spine 3.8 <see cref="SkeletonRenderer"/>
/// via <see cref="SkeletonUtilityBone"/> components (spine-unity 3.8 <c>SkeletonUtility</c> parity).
/// </summary>
[AddComponentMenu("Spine 3.8/Skeleton Utility")]
public sealed class SkeletonUtility : MonoBehaviour
{
    public Transform? BoneRoot;
    public SkeletonRenderer? SkeletonRenderer;

    [NonSerialized] private readonly List<SkeletonUtilityBone> _utilityBones = [];
    [NonSerialized] private bool _hasOverrideBones;
    [NonSerialized] private SkeletonAnimation? _subscribedAnim;
    [NonSerialized] private SkeletonAnimator? _subscribedAnimator;

    public IReadOnlyList<SkeletonUtilityBone> UtilityBones => _utilityBones;

    public override void OnEnable()
    {
        SkeletonRenderer ??= GameObject?.GetComponent<SkeletonRenderer>();
        Subscribe();
        CollectBones();
    }

    public override void OnDisable()
    {
        Unsubscribe();
    }

    /// <summary>Scans child <see cref="SkeletonUtilityBone"/> components and binds them to live Spine bones.</summary>
    public void CollectBones()
    {
        _utilityBones.Clear();
        _hasOverrideBones = false;

        SkeletonRenderer ??= GameObject?.GetComponent<SkeletonRenderer>();
        Skeleton? skeleton = SkeletonRenderer?.Skeleton;
        if (skeleton == null || GameObject == null)
            return;

        foreach (SkeletonUtilityBone ub in GameObject.GetComponentsInChildren<SkeletonUtilityBone>())
        {
            ub.Utility = this;
            ub.ResolveBone(skeleton);
            _utilityBones.Add(ub);
            if (ub.Mode == SkeletonUtilityBoneMode.Override)
                _hasOverrideBones = true;
        }
    }

    /// <summary>Spawns a full Transform + <see cref="SkeletonUtilityBone"/> hierarchy mirroring every bone in the skeleton.</summary>
    public GameObject? SpawnHierarchy(
        SkeletonUtilityBoneMode mode = SkeletonUtilityBoneMode.Follow,
        bool pos = true,
        bool rot = true,
        bool scale = true)
    {
        SkeletonRenderer ??= GameObject?.GetComponent<SkeletonRenderer>();
        Skeleton? skeleton = SkeletonRenderer?.Skeleton;
        if (skeleton == null || GameObject == null)
            return null;

        GameObject rootGo;
        if (BoneRoot != null)
        {
            rootGo = BoneRoot.GameObject;
        }
        else
        {
            rootGo = new GameObject("SkeletonUtility-SkeletonRoot");
            rootGo.SetParent(GameObject, worldPositionStays: false);
            BoneRoot = rootGo.Transform;
        }

        var map = new Dictionary<Bone, GameObject>(skeleton.Bones.Count);
        ExposedList<Bone> bones = skeleton.Bones;
        for (int i = 0; i < bones.Count; i++)
        {
            Bone b = bones.Items[i];
            var go = new GameObject(b.Data.Name);
            GameObject parentGo = b.Parent != null && map.TryGetValue(b.Parent, out GameObject? p) ? p : rootGo;
            go.SetParent(parentGo, worldPositionStays: false);

            var ub = go.AddComponent<SkeletonUtilityBone>();
            ub.Utility = this;
            ub.BoneName = b.Data.Name;
            ub.Mode = mode;
            ub.Position = pos;
            ub.Rotation = rot;
            ub.Scale = scale;
            ub.SetBone(b);
            ub.DoUpdate(SkeletonUtilityBone.UpdatePhase.World);

            map[b] = go;
        }

        CollectBones();
        return rootGo;
    }

    private void OnUpdateLocalAnim(SkeletonAnimation _) => ApplyPhase(SkeletonUtilityBone.UpdatePhase.Local);
    private void OnUpdateWorldAnim(SkeletonAnimation _) => ApplyPhase(SkeletonUtilityBone.UpdatePhase.World);
    private void OnUpdateLocalAnimator(SkeletonAnimator _) => ApplyPhase(SkeletonUtilityBone.UpdatePhase.Local);
    private void OnUpdateWorldAnimator(SkeletonAnimator _) => ApplyPhase(SkeletonUtilityBone.UpdatePhase.World);

    public void ApplyPhase(SkeletonUtilityBone.UpdatePhase phase)
    {
        if (phase == SkeletonUtilityBone.UpdatePhase.Local && !_hasOverrideBones)
            return;

        for (int i = 0; i < _utilityBones.Count; i++)
        {
            SkeletonUtilityBone ub = _utilityBones[i];
            if (ub.Enabled && !ub.IsDisposed)
                ub.DoUpdate(phase);
        }
    }

    private void Subscribe()
    {
        Unsubscribe();
        if (SkeletonRenderer is SkeletonAnimation anim)
        {
            _subscribedAnim = anim;
            _subscribedAnim.UpdateLocal += OnUpdateLocalAnim;
            _subscribedAnim.UpdateWorld += OnUpdateWorldAnim;
        }
        else if (SkeletonRenderer is SkeletonAnimator animator)
        {
            _subscribedAnimator = animator;
            _subscribedAnimator.UpdateLocal += OnUpdateLocalAnimator;
            _subscribedAnimator.UpdateWorld += OnUpdateWorldAnimator;
        }
    }

    private void Unsubscribe()
    {
        if (_subscribedAnim != null)
        {
            _subscribedAnim.UpdateLocal -= OnUpdateLocalAnim;
            _subscribedAnim.UpdateWorld -= OnUpdateWorldAnim;
            _subscribedAnim = null;
        }
        if (_subscribedAnimator != null)
        {
            _subscribedAnimator.UpdateLocal -= OnUpdateLocalAnimator;
            _subscribedAnimator.UpdateWorld -= OnUpdateWorldAnimator;
            _subscribedAnimator = null;
        }
    }
}
