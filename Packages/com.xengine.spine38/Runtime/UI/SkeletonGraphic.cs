using System;
using System.Collections.Generic;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>
/// xgui <see cref="MaskableGraphic"/> that poses a Spine 3.8 skeleton into the Canvas mesh
/// using the PMA <c>Spine/SkeletonUI</c> shader (with RectMask &amp; Stencil support and single-pass color tint).
/// </summary>
[AddComponentMenu("Spine 3.8/Skeleton Graphic (UI)")]
public class SkeletonGraphic : MaskableGraphic
{
    public AssetRef<SkeletonDataAsset> SkeletonDataAsset;
    public string AnimationName = "";
    public bool Loop;
    public float TimeScale = 1f;
    public bool UnscaledTime;
    public string InitialSkinName = "";
    public float MeshScale = 1f;
    public bool Freeze;
    public bool PmaVertexColors = true;
    public bool FlipX;
    public bool FlipY;

    [NonSerialized] private Skeleton? _skeleton;
    [NonSerialized] private AnimationState? _state;
    [NonSerialized] private readonly SpineMeshGenerator _generator = new();
    [NonSerialized] private bool _initialized;
    [NonSerialized] private Texture2D? _mainTex;
    [NonSerialized] private DateTime _lastEditTickUtc;
    [NonSerialized] private long _lastEditTickFrame = -1;
    [NonSerialized] private Float2 _lastPivotOffset;

    /// <summary>When false, edit-mode mesh rebuilds do not auto-advance the animation.</summary>
    [NonSerialized] public bool EditModeAutoTick = true;

    public Skeleton? Skeleton
    {
        get
        {
            Initialize(overwrite: false);
            return _skeleton;
        }
    }

    public AnimationState AnimationState
    {
        get
        {
            Initialize(overwrite: false);
            return _state!;
        }
    }

    public int BatchCount => _generator.BatchCount;

    public Texture2D? GetBatchTexture(int index)
        => index >= 0 && index < _generator.BatchCount ? _generator.GetBatch(index).Texture : null;

    internal Float2 LastPivotOffset => _lastPivotOffset;

    public event AnimationState.TrackEntryEventDelegate? AnimationEvent;
    public event AnimationState.TrackEntryDelegate? AnimationComplete;
    public event Action<SkeletonGraphic>? UpdateLocal;
    public event Action<SkeletonGraphic>? UpdateWorld;
    public event Action<SkeletonGraphic>? UpdateComplete;

    public override Material GetMaterial()
    {
        if (Material.Res != null)
            return base.GetMaterial();

        Material mat = PmaVertexColors
            ? SpineShaderLibrary.ResolveUIMaterial()
            : SpineShaderLibrary.ResolveStraightAlphaMaterial();

        if (GameObject != null)
        {
            foreach (MonoBehaviour comp in GameObject.GetComponents())
            {
                if (comp is IMaterialModifier mod)
                    mat = mod.GetModifiedMaterial(mat) ?? mat;
            }
        }
        return mat;
    }

    public void Initialize(bool overwrite)
    {
        if (_initialized && !overwrite && _state != null)
            return;

        DetachState();
        SkeletonDataAsset? asset = SkeletonDataAsset.ResWeak
            ?? AssetDatabase.Get(SkeletonDataAsset.AssetID) as SkeletonDataAsset;
        if (asset == null)
        {
            _initialized = false;
            return;
        }

        _skeleton = new Skeleton(asset.GetSkeletonData());
        _skeleton.SetToSetupPose();
        if (!string.IsNullOrEmpty(InitialSkinName))
        {
            Skin? skin = _skeleton.Data.FindSkin(InitialSkinName);
            if (skin != null)
            {
                _skeleton.SetSkin(skin);
                _skeleton.SetSlotsToSetupPose();
            }
        }
        ApplyFlip(_skeleton);
        _skeleton.UpdateWorldTransform();

        _state = new AnimationState(asset.GetAnimationStateData());
        _state.Event += OnSpineEvent;
        _state.Complete += OnSpineComplete;
        if (!string.IsNullOrEmpty(AnimationName))
        {
            global::Spine.Animation? animation = _skeleton.Data.FindAnimation(AnimationName);
            if (animation != null)
                _state.SetAnimation(0, animation, Loop);
        }

        _initialized = true;
        SetVerticesDirty();
    }

    public void SetSkeleton(Skeleton skeleton)
    {
        DetachState();
        _skeleton = skeleton;
        _state = new AnimationState(new AnimationStateData(skeleton.Data));
        _state.Event += OnSpineEvent;
        _state.Complete += OnSpineComplete;
        _initialized = true;
        SetVerticesDirty();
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
        }

        TrackEntry entry = _state.SetAnimation(trackIndex, animation, loop);
        SetVerticesDirty();
        return entry;
    }

    public override void LateUpdate()
    {
        if (Freeze)
            return;
        UpdateAnimation(UnscaledTime ? Time.UnscaledDeltaTime : Time.DeltaTime);
    }

    public void UpdateAnimation(float deltaTime)
    {
        Initialize(overwrite: false);
        if (_state == null || _skeleton == null)
            return;

        float scaled = deltaTime * TimeScale;
        _state.Update(scaled);
        _state.Apply(_skeleton);
        _skeleton.Update(scaled);
        ApplyFlip(_skeleton);
        UpdateLocal?.Invoke(this);
        _skeleton.UpdateWorldTransform();
        UpdateWorld?.Invoke(this);
        SetVerticesDirty();
        UpdateComplete?.Invoke(this);
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        if (_skeleton == null)
            Initialize(overwrite: false);
        long frame = Time.FrameCount;
        if (!Application.IsPlaying && !Freeze && EditModeAutoTick && (frame <= 0 || _lastEditTickFrame != frame))
        {
            if (frame > 0)
                _lastEditTickFrame = frame;
            UpdateAnimation(EditModeDeltaTime());
        }
        if (_skeleton == null)
            return;

        // Pass Color.White here: Graphic.PopulateProperties supplies `_MainColor = Color * CanvasGroup.Alpha`
        // once in the shader, preventing Color^2 double-tinting and Alpha^2 halo darkening!
        var settings = new SpineMeshGeneratorSettings
        {
            PmaVertexColors = PmaVertexColors,
            TintBlack = false,
            AddNormals = false,
            ZSpacing = 0f,
        };
        _generator.Build(_skeleton, Color.White, in settings);

        Float2 offset = Float2.Zero;
        RectTransform? rt = GameObject.RectTransform;
        if (rt != null)
        {
            Float2 size = rt.ComputedRect.Size;
            offset = new Float2((0.5f - rt.Pivot.X) * size.X, (0.5f - rt.Pivot.Y) * size.Y);
        }
        _lastPivotOffset = offset;

        SpineUiMeshWriter.Write(vh.Builder, _generator, MeshScale, offset);
        if (_generator.BatchCount > 0)
            _mainTex = _generator.GetBatch(0).Texture;
    }

    public override void PopulateProperties(PropertyState props, in UIContext context)
    {
        base.PopulateProperties(props, context);
        props.SetTexture("_MainTex", _mainTex ?? Texture2D.LoadDefault(DefaultTexture.White));
    }

    private void ApplyFlip(Skeleton skeleton)
    {
        float absX = MathF.Abs(skeleton.ScaleX);
        float absY = MathF.Abs(skeleton.ScaleY);
        if (absX < 1e-6f) absX = 1f;
        if (absY < 1e-6f) absY = 1f;
        skeleton.ScaleX = FlipX ? -absX : absX;
        skeleton.ScaleY = FlipY ? -absY : absY;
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

    public override void OnDispose()
    {
        DetachState();
        _skeleton = null;
        _initialized = false;
        base.OnDispose();
    }

    private void OnSpineEvent(TrackEntry entry, Event e) => AnimationEvent?.Invoke(entry, e);
    private void OnSpineComplete(TrackEntry entry) => AnimationComplete?.Invoke(entry);

    private void DetachState()
    {
        if (_state == null)
            return;
        _state.Event -= OnSpineEvent;
        _state.Complete -= OnSpineComplete;
        _state = null;
    }
}
