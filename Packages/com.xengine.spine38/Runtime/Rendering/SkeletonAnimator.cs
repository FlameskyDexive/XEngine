using System;
using System.Collections.Generic;

using Spine;

using XEngine.Animation;
using XEngine.Runtime;

namespace XEngine.Spine38;

/// <summary>
/// Drives a Spine 3.8 <see cref="SkeletonRenderer"/> from an XEngine <see cref="Animator"/>
/// state machine (zero-alloc per-frame hash lookup via <see cref="AnimatorStateInfo"/>),
/// matching spine-unity 3.8 <c>SkeletonMecanim</c> / <c>SkeletonAnimator</c>.
/// </summary>
[AddComponentMenu("Spine 3.8/Skeleton Animator (Mecanim)")]
public class SkeletonAnimator : SkeletonRenderer
{
    public enum MixMode
    {
        AlwaysMix = 0,
        MixNext = 1,
        Hard = 2,
    }

    public Animator? Animator;
    public string InitialSkinName = "";
    public MixMode LayerMixMode = MixMode.AlwaysMix;
    public bool AutoReset = true;

    [NonSerialized] private readonly Dictionary<string, global::Spine.Animation> _animationLookup = new(StringComparer.Ordinal);
    [NonSerialized] private readonly Dictionary<int, global::Spine.Animation> _animationByHash = [];
    [NonSerialized] private bool _initialized;
    [NonSerialized] private float _previousTime;

    public event Action<SkeletonAnimator>? UpdateLocal;
    public event Action<SkeletonAnimator>? UpdateWorld;
    public event Action<SkeletonAnimator>? UpdateComplete;

    public void Initialize(bool overwrite)
    {
        if (_initialized && !overwrite && _skeleton != null)
            return;

        EnsureSkeleton();
        if (_skeleton == null)
        {
            _initialized = false;
            return;
        }

        if (!string.IsNullOrEmpty(InitialSkinName))
        {
            Skin? skin = _skeleton.Data.FindSkin(InitialSkinName);
            if (skin != null)
            {
                _skeleton.SetSkin(skin);
                _skeleton.SetSlotsToSetupPose();
            }
        }

        _animationLookup.Clear();
        _animationByHash.Clear();
        ExposedList<global::Spine.Animation> anims = _skeleton.Data.Animations;
        for (int i = 0; i < anims.Count; i++)
        {
            global::Spine.Animation a = anims.Items[i];
            _animationLookup[a.Name] = a;
            _animationByHash[AnimationNameHash.Hash(a.Name)] = a;
        }

        Animator ??= GameObject?.GetComponent<Animator>();
        ApplyFlipToSkeleton(_skeleton);
        _skeleton.UpdateWorldTransform();
        _initialized = true;
    }

    /// <summary>
    /// Samples a named Spine animation directly onto the skeleton at <paramref name="timeSeconds"/>
    /// with blend weight <paramref name="alpha"/> (useful for Mecanim bridge scripts &amp; tests).
    /// </summary>
    public bool ApplyAnimation(
        string animationName,
        float timeSeconds,
        bool loop = true,
        float alpha = 1f,
        MixBlend mixBlend = MixBlend.Replace)
    {
        Initialize(overwrite: false);
        if (_skeleton == null || string.IsNullOrEmpty(animationName))
            return false;

        if (!_animationLookup.TryGetValue(animationName, out global::Spine.Animation? anim))
            return false;

        if (AutoReset && mixBlend == MixBlend.Replace && alpha >= 0.999f)
            _skeleton.SetToSetupPose();

        float lastTime = _previousTime;
        anim.Apply(_skeleton, lastTime, timeSeconds, loop, events: null, alpha, mixBlend, MixDirection.In);
        _previousTime = timeSeconds;

        ApplyFlipToSkeleton(_skeleton);
        UpdateLocal?.Invoke(this);
        _skeleton.UpdateWorldTransform();
        UpdateWorld?.Invoke(this);
        RebuildMesh();
        UpdateComplete?.Invoke(this);
        return true;
    }

    public override void LateUpdate()
    {
        Initialize(overwrite: false);
        if (_skeleton == null)
            return;

        Animator ??= GameObject?.GetComponent<Animator>();
        if (Animator != null && Animator.Enabled)
        {
            ApplyFromAnimator(Animator);
        }

        ApplyFlipToSkeleton(_skeleton);
        UpdateLocal?.Invoke(this);
        _skeleton.UpdateWorldTransform();
        UpdateWorld?.Invoke(this);
        RebuildMesh();
        UpdateComplete?.Invoke(this);
    }

    private void ApplyFromAnimator(Animator animator)
    {
        AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(0);
        global::Spine.Animation? curAnim = null;

        if (current.nameHash != 0)
            _animationByHash.TryGetValue(current.nameHash, out curAnim);

        if (curAnim == null && animator.CurrentClip != null && !string.IsNullOrEmpty(animator.CurrentClip.Name))
            _animationLookup.TryGetValue(animator.CurrentClip.Name, out curAnim);

        if (curAnim == null)
            return;

        if (AutoReset)
            _skeleton!.SetToSetupPose();

        float duration = current.length > 0f ? current.length : curAnim.Duration;
        float sampleTime = current.normalizedTime * duration;
        curAnim.Apply(_skeleton!, _previousTime, sampleTime, current.isLooping, events: null, 1f, MixBlend.Replace, MixDirection.In);
        _previousTime = sampleTime;

        if (LayerMixMode != MixMode.Hard && animator.IsInTransition(0))
        {
            AnimatorStateInfo next = animator.GetNextAnimatorStateInfo(0);
            if (next.nameHash != 0 && _animationByHash.TryGetValue(next.nameHash, out global::Spine.Animation? nextAnim))
            {
                float nextDur = next.length > 0f ? next.length : nextAnim.Duration;
                float nextTime = next.normalizedTime * nextDur;
                float blendAlpha = Math.Clamp(next.normalizedTime, 0f, 1f);
                nextAnim.Apply(_skeleton!, 0f, nextTime, next.isLooping, events: null, blendAlpha, MixBlend.Replace, MixDirection.In);
            }
        }
    }

    public override void InvalidateSkeleton()
    {
        _initialized = false;
        _animationLookup.Clear();
        _animationByHash.Clear();
        base.InvalidateSkeleton();
    }
}

/// <summary>Spine 3.8 compatibility alias for <see cref="SkeletonAnimator"/>.</summary>
[AddComponentMenu("Spine 3.8/Skeleton Mecanim")]
public sealed class SkeletonMecanim : SkeletonAnimator
{
}
