using System;
using System.Collections.Generic;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;

namespace XEngine.Spine38;

/// <summary>Controls how much work <see cref="SkeletonAnimation.UpdateAnimation"/> performs each tick.</summary>
public enum SpineUpdateMode
{
    Nothing = 0,
    OnlyAnimationStatus = 1,
    EverythingExceptMesh = 2,
    FullUpdate = 3,
}

/// <summary>
/// Poses a <see cref="SkeletonRenderer"/> from <see cref="AnimationState"/> each LateUpdate.
/// </summary>
[AddComponentMenu("Spine 3.8/Skeleton Animation")]
public class SkeletonAnimation : SkeletonRenderer
{
    public string AnimationName = "";
    public bool Loop;
    public float TimeScale = 1f;
    public bool UnscaledTime;
    public string InitialSkinName = "";
    public SpineUpdateMode UpdateMode = SpineUpdateMode.FullUpdate;

    [NonSerialized] private AnimationState? _state;
    [NonSerialized] private bool _initialized;
    [NonSerialized] private string _appliedAnimationName = "";
    [NonSerialized] private DateTime _lastEditTickUtc;
    [NonSerialized] private long _lastEditTickFrame = -1;

    /// <summary>
    /// When true (default), edit-mode scene rendering advances the animation once per frame.
    /// Inspector previews set this to false so playback speed, pausing, and frame scrubbing are
    /// driven solely by the preview transport.
    /// </summary>
    [NonSerialized] public bool EditModeAutoTick = true;

    public AnimationState AnimationState
    {
        get
        {
            Initialize(overwrite: false);
            return _state!;
        }
    }

    public event AnimationState.TrackEntryDelegate? AnimationStart;
    public event AnimationState.TrackEntryDelegate? AnimationInterrupt;
    public event AnimationState.TrackEntryDelegate? AnimationEnd;
    public event AnimationState.TrackEntryDelegate? AnimationDispose;
    public event AnimationState.TrackEntryDelegate? AnimationComplete;
    public event AnimationState.TrackEntryEventDelegate? AnimationEvent;

    /// <summary>Called before <see cref="AnimationState.Apply"/> runs.</summary>
    public event Action<SkeletonAnimation>? BeforeApply;

    /// <summary>Called after <see cref="AnimationState.Apply"/> and before <see cref="Skeleton.UpdateWorldTransform"/>.</summary>
    public event Action<SkeletonAnimation>? UpdateLocal;

    /// <summary>Called immediately after <see cref="Skeleton.UpdateWorldTransform"/> (used by <see cref="BoneFollower"/>).</summary>
    public event Action<SkeletonAnimation>? UpdateWorld;

    /// <summary>Called after the animation update and mesh rebuild complete.</summary>
    public event Action<SkeletonAnimation>? UpdateComplete;

    public void Initialize(bool overwrite)
    {
        if (_initialized && !overwrite && _state != null)
            return;

        DetachState();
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

        SkeletonDataAsset? asset = SkeletonDataAsset.ResWeak
            ?? AssetDatabase.Get(SkeletonDataAsset.AssetID) as SkeletonDataAsset;
        AnimationStateData stateData = asset != null
            ? asset.GetAnimationStateData()
            : new AnimationStateData(_skeleton.Data);
        _state = new AnimationState(stateData);
        _state.Start += OnSpineStart;
        _state.Interrupt += OnSpineInterrupt;
        _state.End += OnSpineEnd;
        _state.Dispose += OnSpineDispose;
        _state.Complete += OnSpineComplete;
        _state.Event += OnSpineEvent;

        if (!string.IsNullOrEmpty(AnimationName))
        {
            global::Spine.Animation? animation = _skeleton.Data.FindAnimation(AnimationName);
            if (animation != null)
                _state.SetAnimation(0, animation, Loop);
            _appliedAnimationName = AnimationName;
        }

        ApplyFlipToSkeleton(_skeleton);
        _skeleton.UpdateWorldTransform();
        _initialized = true;
    }

    public TrackEntry? SetAnimation(int trackIndex, string animationName, bool loop)
    {
        Initialize(overwrite: false);
        if (_state == null || _skeleton == null || string.IsNullOrEmpty(animationName))
            return null;

        global::Spine.Animation? animation = _skeleton.Data.FindAnimation(animationName);
        if (animation == null)
            return null;

        if (trackIndex == 0)
        {
            AnimationName = animationName;
            Loop = loop;
            _appliedAnimationName = animationName;
        }

        return _state.SetAnimation(trackIndex, animation, loop);
    }

    public TrackEntry? SetAnimation(int trackIndex, AnimationReferenceAsset? animation, bool loop)
    {
        if (animation == null)
            return null;
        global::Spine.Animation? resolved = animation.GetAnimation();
        if (resolved == null)
            return SetAnimation(trackIndex, animation.AnimationName, loop);

        Initialize(overwrite: false);
        if (_state == null)
            return null;

        if (trackIndex == 0)
        {
            AnimationName = resolved.Name;
            Loop = loop;
            _appliedAnimationName = resolved.Name;
        }

        return _state.SetAnimation(trackIndex, resolved, loop);
    }

    public TrackEntry? AddAnimation(int trackIndex, string animationName, bool loop, float delay)
    {
        Initialize(overwrite: false);
        if (_state == null || _skeleton == null || string.IsNullOrEmpty(animationName))
            return null;

        global::Spine.Animation? animation = _skeleton.Data.FindAnimation(animationName);
        return animation == null ? null : _state.AddAnimation(trackIndex, animation, loop, delay);
    }

    public TrackEntry? AddAnimation(int trackIndex, AnimationReferenceAsset? animation, bool loop, float delay)
    {
        if (animation == null)
            return null;
        global::Spine.Animation? resolved = animation.GetAnimation();
        if (resolved == null)
            return AddAnimation(trackIndex, animation.AnimationName, loop, delay);

        Initialize(overwrite: false);
        return _state?.AddAnimation(trackIndex, resolved, loop, delay);
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        Initialize(overwrite: false);
        long frame = Time.FrameCount;
        if (!Application.IsPlaying && EditModeAutoTick && (frame <= 0 || _lastEditTickFrame != frame))
        {
            if (frame > 0)
                _lastEditTickFrame = frame;
            UpdateAnimation(EditModeDeltaTime());
        }
        base.OnRenderCollect(camera, renderables, lights);
    }

    public override void LateUpdate()
        => UpdateAnimation(UnscaledTime ? Time.UnscaledDeltaTime : Time.DeltaTime);

    public void UpdateAnimation(float deltaTime)
    {
        if (UpdateMode == SpineUpdateMode.Nothing)
            return;

        Initialize(overwrite: false);
        if (_state == null || _skeleton == null)
            return;

        SyncInspectorAnimation();
        float scaled = deltaTime * TimeScale;
        _state.Update(scaled);

        if (UpdateMode == SpineUpdateMode.OnlyAnimationStatus)
            return;

        BeforeApply?.Invoke(this);
        _state.Apply(_skeleton);
        _skeleton.Update(scaled);
        ApplyFlipToSkeleton(_skeleton);
        UpdateLocal?.Invoke(this);
        _skeleton.UpdateWorldTransform();
        UpdateWorld?.Invoke(this);

        if (UpdateMode == SpineUpdateMode.FullUpdate)
            RebuildMesh();

        UpdateComplete?.Invoke(this);
    }

    public override void InvalidateSkeleton()
    {
        DetachState();
        _initialized = false;
        _appliedAnimationName = "";
        base.InvalidateSkeleton();
    }

    public override void OnDispose()
    {
        DetachState();
        _initialized = false;
        base.OnDispose();
    }

    private void SyncInspectorAnimation()
    {
        if (_state == null || _skeleton == null)
            return;
        if (string.Equals(AnimationName, _appliedAnimationName, StringComparison.Ordinal))
            return;

        if (string.IsNullOrEmpty(AnimationName))
        {
            _state.ClearTrack(0);
            _appliedAnimationName = AnimationName;
            return;
        }

        global::Spine.Animation? animation = _skeleton.Data.FindAnimation(AnimationName);
        if (animation != null)
            _state.SetAnimation(0, animation, Loop);
        _appliedAnimationName = AnimationName;
    }

    private void OnSpineStart(TrackEntry entry) => AnimationStart?.Invoke(entry);
    private void OnSpineInterrupt(TrackEntry entry) => AnimationInterrupt?.Invoke(entry);
    private void OnSpineEnd(TrackEntry entry) => AnimationEnd?.Invoke(entry);
    private void OnSpineDispose(TrackEntry entry) => AnimationDispose?.Invoke(entry);
    private void OnSpineComplete(TrackEntry entry) => AnimationComplete?.Invoke(entry);
    private void OnSpineEvent(TrackEntry entry, Event e) => AnimationEvent?.Invoke(entry, e);

    private void DetachState()
    {
        if (_state == null)
            return;
        _state.Start -= OnSpineStart;
        _state.Interrupt -= OnSpineInterrupt;
        _state.End -= OnSpineEnd;
        _state.Dispose -= OnSpineDispose;
        _state.Complete -= OnSpineComplete;
        _state.Event -= OnSpineEvent;
        _state = null;
    }

    private float EditModeDeltaTime()
    {
        DateTime now = DateTime.UtcNow;
        float dt = _lastEditTickUtc == default
            ? 0f
            : (float)(now - _lastEditTickUtc).TotalSeconds;
        _lastEditTickUtc = now;
        if (dt <= 0f)
            return 0f;
        return dt > 0.05f ? 0.05f : dt;
    }
}
