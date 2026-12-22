using System;
using System.Collections.Generic;

using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

/// <summary>
/// Renders 3D previews of assets (models, materials, meshes) to a RenderTexture.
/// Creates an isolated Scene with camera + light for clean rendering.
/// Supports orbit camera for interactive previews.
/// </summary>
public partial class PreviewRenderer : IDisposable
{
    // These UNORM targets contain linear shading. Linearize the display grays too,
    // so the UI's final sRGB encode preserves the accepted Model82 / Mesh49 backgrounds.
    private static readonly Color ModelPreviewBackground = LinearBackground(82);
    private static readonly Color MeshPreviewBackground = LinearBackground(49);
    // Unity authors these light colors in sRGB and converts them before linear shading.
    // XEngine light data is already linear, so decode once at this editor boundary.
    private static readonly Color ModelKeyColor = LinearPreviewLight(new Color(.769f, .769f, .769f, 1f));
    private static readonly Color ModelFillColor = LinearPreviewLight(new Color(.4f * .7f, .4f * .7f, .45f * .7f, 0f));
    private static readonly Quaternion ModelKeyOffset = Quaternion.FromEuler(40f, 40f, 0f);
    private static readonly Quaternion ModelFillOffset = Quaternion.FromEuler(340f, 218f, 177f);
    private static readonly Quaternion DefaultKeyRotation = Quaternion.FromEuler(-45f, 45f, 0f);
    // Unity's MaterialEditor preview (7000.0.0a8): DoRenderPreview draws the "sphere" of
    // Previews/PreviewMaterials.fbx (radius 0.6) with PreviewScene's camera 5 units away, a 15°
    // field of view and near / far 2 / 10. The silhouette is tan(asin(0.12)) / tan(7.5°) = 91.8%
    // of the preview's half height, seen with the weak perspective of r / d = 0.12.
    internal const float MaterialPreviewDistance = 5f;
    internal const float MaterialPreviewRadius = 0.6f;
    private const float MaterialPreviewHalfFov = 15f * MathF.PI / 360f;
    private const float MaterialPreviewNearClip = 2f;
    private const float MaterialPreviewFarClip = 10f;
    // Unity's camera sits on -Z, where the sphere's texture seam faces it (see
    // CreateMaterialPreviewSphere); the orbit camera must stand on that same side.
    internal const float MaterialPreviewYaw = 180f;
    // PreviewGUI.Drag2D turns the preview 140° per preview-height of dragging, three times
    // faster while Shift is held.
    internal const float MaterialPreviewDragDegrees = 140f;
    internal const float MaterialPreviewFastDragMultiplier = 3f;
    private static readonly Quaternion MaterialKeyOffset = Quaternion.FromEuler(50f, 50f, 0f);
    private static readonly Float4 MaterialPreviewAmbient = new(.2f, .2f, .2f, 0f);

    private Scene _scene;
    private GameObject _cameraGo;
    private Camera _camera;
    private GameObject _lightGo;
    private DirectionalLight _light;
    private GameObject? _fillLightGo;
    private DirectionalLight? _fillLight;
    private readonly Scene.AmbientLightParams _defaultAmbient;
    private bool _modelLighting;
    private bool _materialPreview;
    private ulong _materialStateHash;
    private ulong _materialKeywordHash;
    private bool _linearPreviewOutput;
    private GameObject? _subjectGo;
    private Material? _ownedMeshMaterial;
    private MeshPreviewWireframe? _meshWireframe;
    private bool _showMeshWireframe = true;
    private string _meshWireframeUnavailable = "";
    private Mesh? _meshWireframeSource;
    private uint _meshWireframeVersion;
    private RenderTexture? _rt;

    private Animator? _previewAnimator;
    private AnimationClipPlayable? _previewClipPlayable;
    private BlendTreePlayable? _previewBlendTree;
    private bool _previewPlaying;
    private bool _previewDirty = true;
    private bool _hovered;
    private float _lastPreviewX, _lastPreviewY, _lastPreviewW, _lastPreviewH;
    private bool _hasSkinnedAvatar;
    private float _previewSpeed = 1f;
    private string _previewClipName = "";
    private static Mesh? s_previewSphere;
    // A static RT can sit untouched beyond the asset backend's idle timeout. Keep only the
    // current subject's families resident, independently of other previews/scenes.
    private readonly object _previewAssetOwner = new();
    private readonly System.Collections.Generic.HashSet<Guid> _previewAssetLocks = new();

    /// <summary>Whether to draw a grid plane in the preview.</summary>
    public bool ShowGrid
    {
        get => _showGrid;
        set
        {
            if (_showGrid == value) return;
            _showGrid = value;
            MarkPreviewDirty();
        }
    }
    private bool _showGrid;

    public bool CanShowMeshWireframe => _meshWireframe != null && !IsMeshUvLayout
        && (!IsMeshBlendShape || _meshBlendShapeEdges != null);
    public string MeshWireframeUnavailable => _meshWireframeUnavailable;
    public bool ShowMeshWireframe
    {
        get => _showMeshWireframe;
        set
        {
            if (IsMeshUvLayout || (IsMeshBlendShape && _meshBlendShapeEdges == null)) return;
            if (_showMeshWireframe == value) return;
            _showMeshWireframe = value;
            if (_meshWireframe == null) return;
            _meshWireframe.Object.Enabled = value;
            MarkPreviewDirty();
        }
    }

    // Orbit camera state
    private float _orbitYaw = 30f;
    private float _orbitPitch = 20f;
    private float _orbitDistance = 3f;
    private Float3 _orbitTarget = Float3.Zero;
    private AABB _frameBounds = AABB.FromCenterAndSize(Float3.Zero, Float3.One);
    private float _resetYaw = 30f, _resetPitch = 20f;
    private float _frameDistanceScale = 1f;

    /// <summary>Left-drag pans instead of orbiting. Shift-drag also pans.</summary>
    public bool PanEnabled { get; set; }

    public RenderTexture? Result => _rt;
    public GameObject? Subject => _subjectGo;
    public int Width { get; private set; }
    public int Height { get; private set; }
    internal ulong RenderCount { get; private set; }

    public PreviewRenderer(int width = 256, int height = 256)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);

        _scene = new Scene();
        _scene.Name = "Preview";
        _defaultAmbient = _scene.Ambient;

        // Camera
        _cameraGo = new GameObject("PreviewCamera");
        _cameraGo.HideFlags = HideFlags.HideAndDontSave | HideFlags.NoGizmos;
        _camera = _cameraGo.AddComponent<Camera>();
        _camera.FieldOfView = 35f;
        _camera.NearClipPlane = 0.01f;
        _camera.FarClipPlane = 100f;
        ApplyPreviewCameraSettings(_camera);
        _scene.Add(_cameraGo);

        // Light
        _lightGo = new GameObject("PreviewLight");
        _lightGo.HideFlags = HideFlags.HideAndDontSave | HideFlags.NoGizmos;
        _lightGo.Transform.Rotation = DefaultKeyRotation;
        _light = _lightGo.AddComponent<DirectionalLight>();
        _light.Intensity = 1f;
        _light.CastShadows = false;
        _scene.Add(_lightGo);

        _scene.Enable();

        EnsureRT();
        UpdateCameraPosition();
    }

    /// <summary>Set up the preview to show a prefab (model imports are prefabs too — prowl-sync M4.1).</summary>
    public void SetupForModel(PrefabAsset model)
    {
        ClearSubject();
        if (model == null) return;

        // Instantiate the model's GO hierarchy for preview
        _subjectGo = model.Instantiate();
        if (_subjectGo == null) { _subjectGo = new GameObject("PreviewSubject"); return; }
        _subjectGo.Name = "PreviewSubject";
        _subjectGo.HideFlags = HideFlags.HideAndDontSave;

        AABB bounds = NormalizeSubjectToUnitCube(_subjectGo);

        _scene.Add(_subjectGo);
        FrameGameObjectSubject(bounds);
    }

    /// <summary>Set up the preview to show a Mesh with a material.</summary>
    public void SetupForMesh(Mesh mesh, Material? material = null)
    {
        ClearSubject();
        if (mesh == null) return;
        SetLinearPreviewOutput(MeshPreviewBackground);

        _subjectGo = new GameObject("PreviewSubject");
        _subjectGo.HideFlags = HideFlags.HideAndDontSave;
        var renderer = _subjectGo.AddComponent<MeshRenderer>();
        renderer.Mesh = mesh;
        if (material == null)
        {
            // An independent Mesh has no model material assignment. Standard's grid is
            // useful for new scene materials, but obscures geometry in this preview.
            _ownedMeshMaterial = new Material(Shader.LoadDefault(DefaultShader.Standard));
            _ownedMeshMaterial.SetTexture("_MainTex",
                new AssetRef<Texture2D>(BuiltInAssets.GuidFor(DefaultTexture.White)));
            _ownedMeshMaterial.SetColor("_MainColor", new Color(0.5f, 0.5f, 0.5f, 1f));
            _ownedMeshMaterial.SetFloat("_EmissionIntensity", 0f);
            renderer.Material = _ownedMeshMaterial;
        }
        else
            renderer.Material = material;

        AABB bounds = NormalizeSubjectToUnitCube(_subjectGo);

        _scene.Add(_subjectGo);
        // Unity rotates its source by 130 degrees from a negative-Z camera.
        // Imported meshes negate source Z, so the equivalent camera yaw is 230.
        if (material == null) FrameSubject(bounds, 230f, 0f);
        else FitToSubject(bounds);
        // Callers supplying a material (e.g. Frame Debugger) own their display policy.
        if (material == null)
        {
            _meshWireframeSource = mesh;
            RefreshMeshWireframe(force: true);
        }
    }

    /// <summary>Set up the preview to show a Prefab's serialized GameObject hierarchy.</summary>
    public void SetupForPrefab(PrefabAsset prefab)
    {
        ClearSubject();
        if (prefab == null) return;

        _subjectGo = prefab.Instantiate();
        if (_subjectGo == null) { _subjectGo = new GameObject("PreviewSubject"); return; }
        _subjectGo.Name = "PreviewSubject";
        _subjectGo.HideFlags = HideFlags.HideAndDontSave;

        // Non-visual prefabs (script-only hierarchies with no MeshRenderers) fall back to a
        // unit-sized default inside the helper, rendering as an empty preview.
        AABB bounds = NormalizeSubjectToUnitCube(_subjectGo);

        _scene.Add(_subjectGo);
        FrameGameObjectSubject(bounds);
    }

    private void FrameGameObjectSubject(AABB bounds)
    {
        SetLinearPreviewOutput(ModelPreviewBackground);
        _modelLighting = true;
        ConfigureSubjectLighting(.7f);
        // Unity 7's model-import Inspector opens the authored front of the asset with a
        // slight elevated pitch. In this camera basis that is yaw 0 / pitch 20. Keep the
        // authored root rotation and align only the camera home/reset direction.
        FrameSubject(bounds, 0f, 20f);
    }

    private void ConfigureSubjectLighting(float intensity)
    {
        _camera.FieldOfView = 30f;
        _light.Color = ModelKeyColor;
        _light.Intensity = intensity;
        EnsureFillLight();
        _fillLight!.Color = ModelFillColor;
        _fillLight.Intensity = intensity;
        _fillLightGo!.Enabled = true;
        _scene.Ambient = new Scene.AmbientLightParams
        {
            Mode = Scene.AmbientLightParams.AmbientMode.Uniform,
            Color = new Float4(.1f, .1f, .1f, 0f),
            Strength = 1f,
        };
    }

    /// <summary>Unity's two preview lights for the material sphere: a white key light and the
    /// tinted fill, both at full intensity, under a flat 0.2 ambient. Unity's light mode 0 leaves
    /// the key alone from another direction.</summary>
    private void ConfigureMaterialLighting()
    {
        bool fill = s_materialPreviewLightMode != 0;
        _materialKeyOffset = fill ? MaterialKeyOffset : MaterialKeyOnlyOffset;
        _camera.FieldOfView = MaterialPreviewFieldOfView(PreviewHeightOverWidth());
        _light.Color = ModelKeyColor;
        _light.Intensity = 1f;
        EnsureFillLight();
        _fillLight!.Color = ModelFillColor;
        _fillLight.Intensity = fill ? 1f : 0f;
        _fillLightGo!.Enabled = true;
        _scene.Ambient = new Scene.AmbientLightParams
        {
            Mode = Scene.AmbientLightParams.AmbientMode.Uniform,
            Color = MaterialPreviewAmbient,
            Strength = 1f,
        };
    }

    /// <summary>Unity's PreviewRenderUtility.Render widens the vertical field of view only when
    /// the preview is taller than it is wide, so the sphere keeps its share of the smaller
    /// dimension.</summary>
    internal static float MaterialPreviewFieldOfView(float heightOverWidth)
        => 2f * MathF.Atan(MathF.Max(1f, heightOverWidth) * MathF.Tan(MaterialPreviewHalfFov)) * 180f / MathF.PI;

    /// <summary>Share of the preview's half height (or width, when narrower) covered by the
    /// sphere's silhouette: r / d = 0.12 seen through the 15° field of view.</summary>
    internal static float MaterialPreviewSilhouetteShare { get; } =
        MathF.Tan(MathF.Asin(MaterialPreviewRadius / MaterialPreviewDistance)) / MathF.Tan(MaterialPreviewHalfFov);

    /// <summary>True while the preview shows a Material on Unity's preview sphere: the view has
    /// no pan or zoom and dragging only turns the sphere.</summary>
    public bool IsMaterialPreview => _materialPreview;

    private float PreviewHeightOverWidth() => (float)Height / Math.Max(1, Width);

    private void EnsureFillLight()
    {
        if (_fillLightGo == null)
        {
            _fillLightGo = new GameObject("PreviewModelFill");
            _fillLightGo.HideFlags = HideFlags.HideAndDontSave | HideFlags.NoGizmos;
            _fillLight = _fillLightGo.AddComponent<DirectionalLight>();
            _fillLight.CastShadows = false;
            _scene.Add(_fillLightGo);
        }
    }

    private void FrameMaterialSubject(MaterialPreviewShape shape = MaterialPreviewShape.Sphere)
    {
        // Like the model preview, the sphere is shaded in linear space and encoded on output.
        SetLinearPreviewOutput(ModelPreviewBackground);
        _materialPreview = true;
        ConfigureMaterialLighting();
        // Unity tilts 3D preview meshes 20° so the top leans toward the viewer; Plane/Quad
        // previews (e.g. Particle shaders with PreviewType = Plane) face the camera straight-on.
        float diameter = MaterialPreviewRadius * 2f;
        _frameBounds = AABB.FromCenterAndSize(Float3.Zero, new Float3(diameter, diameter, diameter));
        FrameSubject(_frameBounds, MaterialPreviewYaw, shape == MaterialPreviewShape.Quad ? 0f : 20f);
    }

    internal static MaterialPreviewShape ResolveInitialMaterialShape(Material material, MaterialPreviewShape? explicitShape)
    {
        if (explicitShape.HasValue)
            return explicitShape.Value;

        var shader = material.Shader;
        if (shader != null && shader.IsValid())
        {
            foreach (var pass in shader.Passes)
            {
                foreach (var kv in pass.Tags)
                {
                    if (string.Equals(kv.Key, "PreviewType", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(kv.Value, "Plane", StringComparison.OrdinalIgnoreCase))
                        return MaterialPreviewShape.Quad;
                }
            }
        }
        return s_materialPreviewShape;
    }

    /// <summary>Set up the preview to show a Material on Unity's preview sphere, framed and lit
    /// like Unity's MaterialEditor preview. <paramref name="shape"/> overrides the remembered
    /// shape; static thumbnails always use the sphere, as Unity's RenderStaticPreview does.</summary>
    public void SetupForMaterial(Material material, MaterialPreviewShape? shape = null)
    {
        ClearSubject();
        if (material == null) return;

        PrepareMaterialAssets(material);

        MaterialPreviewShape initial = ResolveInitialMaterialShape(material, shape);
        Mesh mesh = MaterialPreviewMesh(initial);
        _subjectGo = new GameObject("PreviewSubject");
        _subjectGo.HideFlags = HideFlags.HideAndDontSave;
        var renderer = _subjectGo.AddComponent<MeshRenderer>();
        renderer.Mesh = mesh;

        if (material.Shader == null || !material.Shader.IsValid())
            material.Shader = Shader.LoadDefault(DefaultShader.Standard);
        renderer.Material = material;

        _scene.Add(_subjectGo);

        FrameMaterialSubject(initial);
        _materialShape = initial;
        _frameBounds = mesh.bounds;
        _colorPreviewMaterial = material;
        _materialColors.Refresh(material);
        _materialTextures.Capture(material);
        _materialStateHash = material.GetStateHash();
        _materialKeywordHash = MaterialKeywordHash(material);
    }

    /// <summary>Re-renders when any material value changed. The colour and texture trackers
    /// cover their own kinds; this covers floats, vectors, tiling and keywords, so a slider or
    /// checkbox edit shows on the sphere without orbiting it first.</summary>
    internal void RefreshMaterialPreviewState()
    {
        if (!_materialPreview) return;
        var material = _colorPreviewMaterial;
        if (material == null || material.IsDisposed) return;
        ulong state = material.GetStateHash();
        ulong keywords = MaterialKeywordHash(material);
        if (state == _materialStateHash && keywords == _materialKeywordHash) return;
        _materialStateHash = state;
        _materialKeywordHash = keywords;
        _previewDirty = true;
    }

    private static ulong MaterialKeywordHash(Material material)
    {
        // FNV-1a over the persisted user keywords; the material state hash excludes keywords.
        ulong hash = 1469598103934665603UL;
        unchecked
        {
            List<string>? keywords = material._userKeywords;
            if (keywords == null) return hash;
            for (int i = 0; i < keywords.Count; i++)
            {
                string keyword = keywords[i];
                for (int c = 0; c < keyword.Length; c++)
                {
                    hash ^= keyword[c];
                    hash *= 1099511628211UL;
                }
                hash ^= 0x3B;
                hash *= 1099511628211UL;
            }
        }
        return hash;
    }

    /// <summary>Current preview subject — lets callers attach extra renderers (e.g. the Frame
    /// Debugger's wireframe overlay) after a Setup* call. May be null before any setup.</summary>
    public GameObject? SubjectGameObject => _subjectGo;

    /// <summary>
    /// Drop in a caller-configured GameObject as the preview subject (optional packages, VFX, etc.).
    /// The renderer takes ownership and disposes the previous subject.
    /// </summary>
    public void ReplaceSubject(GameObject subject, AABB? bounds = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ClearSubject();
        _subjectGo = subject;
        _subjectGo.Name = string.IsNullOrEmpty(_subjectGo.Name) ? "PreviewSubject" : _subjectGo.Name;
        HideHierarchy(_subjectGo);
        PrepareSubjectAssets(_subjectGo);
        _scene.Add(_subjectGo);
        FitToSubject(bounds ?? AABB.FromCenterAndSize(Float3.Zero, Float3.One));
    }

    public bool PreviewPlaying
    {
        get => _previewPlaying;
        set
        {
            _previewPlaying = value;
            if (_previewClipPlayable == null) return;
            if (value) _previewClipPlayable.Play();
            else _previewClipPlayable.Pause();
        }
    }

    public bool HasSkinnedAvatar => _hasSkinnedAvatar;
    /// <summary>Source declaration only: zero means unknown, not the editor's preview fallback.</summary>
    public float PreviewFrameRate => (_previewClipPlayable?.Clip ?? _previewAnimator?.CurrentClip)?.FrameRate ?? 0f;
    public float PreviewDuration => _previewClipPlayable != null
        ? (float)(_previewClipPlayable.Duration > 0d ? _previewClipPlayable.Duration : 0d)
        : (_previewAnimator?.CurrentClip?.Duration ?? 0f);
    public float PreviewTime => _previewClipPlayable != null
        ? (float)_previewClipPlayable.Time
        : 0f;
    public float PreviewNormalizedTime
    {
        get
        {
            float d = PreviewDuration;
            return d > 0f ? PreviewTime / d : 0f;
        }
    }

    public float BlendParameter
    {
        get => _previewBlendTree?.ParameterValue ?? 0f;
        set
        {
            if (_previewBlendTree != null)
                _previewBlendTree.ParameterValue = value;
        }
    }

    public bool HasBlendParameter => _previewBlendTree != null;

    /// <summary>Playback speed multiplier for <see cref="TickPreview"/> (Unity Inspector 1.00x).</summary>
    public float PreviewSpeed
    {
        get => _previewSpeed;
        set => _previewSpeed = value < 0.01f ? 0.01f : (value > 8f ? 8f : value);
    }

    public string PreviewClipName => _previewClipName;

    /// <summary>Instantiate a skinned (or skeleton) subject, attach a hidden Animator, and play <paramref name="clip"/>.</summary>
    public void SetupForAnimationClip(AnimationClip clip, EngineObject? avatar)
    {
        ClearSubject();
        if (clip == null) return;

        _subjectGo = InstantiateAvatarOrSkeleton(avatar, clip, out _hasSkinnedAvatar);
        AttachNormalizedSubject(_subjectGo);

        _previewAnimator = AttachHiddenAnimator(_subjectGo);
        _previewClipPlayable = _previewAnimator.Play(clip);
        _previewAnimator.EvaluateGraph(0f);
        _previewPlaying = true;
        _previewClipName = clip.Name ?? "";
    }

    /// <summary>Same as clip preview, driven by the controller's compiled FSM (default state).</summary>
    public void SetupForAnimatorController(AnimatorController controller, EngineObject? avatar)
    {
        ClearSubject();
        if (controller == null) return;

        AnimationClip? firstClip = FirstControllerClip(controller);
        _subjectGo = InstantiateAvatarOrSkeleton(avatar, firstClip, out _hasSkinnedAvatar);
        AttachNormalizedSubject(_subjectGo);

        _previewAnimator = AttachHiddenAnimator(_subjectGo);
        _previewAnimator.SetControllerAsset(controller);
        _previewAnimator.EvaluateGraph(0f);
        _previewClipPlayable = null;
        _previewPlaying = true;
        _previewClipName = controller.Name ?? "";
    }

    /// <summary>1D BlendTree preview: skinned avatar plus a live parameter, or skeleton from the first child clip.</summary>
    public void SetupForBlendTree(BlendTree tree, EngineObject? avatar)
    {
        ClearSubject();
        if (tree == null) return;

        AnimationClip? first = tree.Children.Count > 0 ? tree.Children[0].Clip.Res : null;
        _subjectGo = InstantiateAvatarOrSkeleton(avatar, first, out _hasSkinnedAvatar);
        AttachNormalizedSubject(_subjectGo);

        _previewAnimator = AttachHiddenAnimator(_subjectGo);
        _previewBlendTree = BlendTreePlayable.Build(tree, _previewAnimator.Skeleton!);
        _previewAnimator.PlayPlayable(_previewBlendTree);
        _previewClipPlayable = null;
        _previewPlaying = true;
        _previewClipName = tree.Name ?? "";
    }

    // The normalization wrapper: animation FBXs carry curves on their ROOT node (usually a
    // constant identity/zero TRS), and sampling them absolutely overwrote the unit-cube
    // normalization that NormalizeSubjectToUnitCube had placed on the subject root — the model
    // popped back to raw import size/pivot and the camera (framed for a unit cube) ended up
    // inside it. Parenting the subject under a frame node and moving the normalization THERE
    // keeps it out of the animation's reach; clip frame-0 deltas still compose correctly.
    private GameObject? _subjectFrame;

    private void AttachNormalizedSubject(GameObject subject)
    {
        HideHierarchy(subject);
        AABB bounds = NormalizeSubjectToUnitCube(subject);

        var frame = new GameObject("PreviewSubjectFrame");
        frame.HideFlags = HideFlags.HideAndDontSave;
        frame.Transform.LocalScale = subject.Transform.LocalScale;
        frame.Transform.Position = subject.Transform.Position;
        subject.Transform.LocalScale = Float3.One;
        subject.Transform.Position = Float3.Zero;
        subject.Transform.SetParent(frame.Transform, worldPositionStays: false);

        _subjectFrame = frame;
        _scene.Add(_subjectFrame);
        SetLinearPreviewOutput(MeshPreviewBackground);
        ConfigureSubjectLighting(1.4f);
        // Unity AvatarPreview keeps these lights in world space as the view orbits.
        // Reflect source Z, matching imported geometry; model previews instead attach
        // their lights to the camera in UpdateCameraPosition.
        _lightGo.Transform.Rotation = Quaternion.FromEuler(40f, 140f, 0f);
        _fillLightGo!.Transform.Rotation = Quaternion.FromEuler(340f, 322f, 177f);
        FitToSubject(bounds);
    }

    /// <summary>Advance the isolated preview graph. Does not touch <see cref="Scene.Current"/> or mark the edited scene dirty.</summary>
    public void TickPreview(float dt)
    {
        if (_previewAnimator == null || !_previewPlaying) return;
        _previewAnimator.EvaluateGraph(dt * _previewSpeed);
    }

    public void SeekPreview(float normalizedTime)
    {
        float d = PreviewDuration;
        double t = d > 0f ? Math.Clamp(normalizedTime, 0f, 1f) * d : 0d;
        SetPreviewTime(t);
    }

    /// <summary>Unity Inspector TimeControl's fixed-second keyboard nudge; independent of nominal FPS.</summary>
    public void NudgePreviewTime(float delta)
    {
        if (_previewClipPlayable == null || !float.IsFinite(delta)) return;
        float duration = PreviewDuration, current = PreviewTime;
        if (!float.IsFinite(duration) || !float.IsFinite(current) || duration <= 0f) return;
        if ((delta < 0f && current > -delta) || (delta > 0f && duration - current > delta))
            SetPreviewTime(current + delta);
    }

    private void SetPreviewTime(double t)
    {
        if (_previewClipPlayable != null)
            _previewClipPlayable.SetTime(t);
        _previewAnimator?.EvaluateGraph(0f);
        _previewDirty = true;
    }

    private GameObject InstantiateAvatarOrSkeleton(EngineObject? avatar, AnimationClip? clipForSkeleton, out bool skinned)
    {
        skinned = false;
        GameObject? go = avatar switch
        {
            PrefabAsset prefab => prefab.Instantiate(),
            _ => null,
        };
        if (go != null)
        {
            go.Name = "PreviewSubject";
            skinned = go.GetComponentInChildren<SkinnedMeshRenderer>() != null
                || go.GetComponentInChildren<MeshRenderer>() != null;
            return go;
        }

        if (clipForSkeleton != null)
            return AnimationPreviewAvatar.BuildSkeletonSubject(clipForSkeleton);

        return new GameObject("PreviewSubject");
    }

    private Animator AttachHiddenAnimator(GameObject go)
    {
        var anim = go.GetComponent<Animator>() ?? go.AddComponent<Animator>();
        anim.HideFlags = HideFlags.HideAndDontSave;
        anim.PlayAutomatically = false;
        anim.ApplyRootMotion = false;
        return anim;
    }

    private static AnimationClip? FirstControllerClip(AnimatorController controller)
    {
        var states = controller.States;
        for (int i = 0; i < states.Count; i++)
        {
            AnimationClip? clip = states[i].Motion.Res;
            if (clip != null) return clip;
            BlendTree? bt = states[i].BlendTree?.Res;
            if (bt != null && bt.Children.Count > 0)
            {
                AnimationClip? child = bt.Children[0].Clip.Res;
                if (child != null) return child;
            }
        }
        return null;
    }

    private static void HideHierarchy(GameObject go)
    {
        go.HideFlags = HideFlags.HideAndDontSave;
        var children = go.Children;
        for (int i = 0; i < children.Count; i++)
            HideHierarchy(children[i]);
    }

    /// <summary>Render the preview to the RenderTexture.</summary>
    public void Render()
    {
        if (_rt == null) return;

        _camera.UpdateRenderData();

        var pipeline = _camera.Pipeline ?? StandardRenderPipeline.Default;
        pipeline.Render(_camera, new RenderingData { DisplayGrid = ShowGrid && !IsMeshUvLayout });
        RenderCount++;
        _previewDirty = false;
    }

    /// <summary>
    /// Static material/mesh previews render once (and again on orbit / resize).
    /// Animation previews keep rendering while playing. Hovering alone does NOT re-render:
    /// orbit/zoom interactions mark the preview dirty through UpdateCameraPosition, so an idle
    /// pointer resting on a preview no longer costs a full pipeline submit per frame.
    /// </summary>
    public static bool ShouldRenderPreview(bool dirty, bool hovered, bool livePlaying)
        => dirty || livePlaying;

    /// <summary>
    /// Inspector / thumbnail cameras must not inherit the missing-component default
    /// (post and shadows on). That path compiles the full stack on first select.
    /// </summary>
    public static void ApplyPreviewCameraSettings(Camera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        camera.ClearFlags = CameraClearFlags.SolidColor;
        camera.ClearColor = Game.FrameClearColor(isEditor: true);
        var extra = camera.GetComponent<StandardAdditionalCameraData>()
            ?? camera.AddComponent<StandardAdditionalCameraData>();
        extra.RenderPostProcessing = false;
        extra.RenderShadows = false;
        extra.Antialiasing = CameraAntialiasing.None;
    }

    /// <summary>
    /// Unity 7000.0.0a8 previews materials on the "sphere" mesh of Previews/PreviewMaterials.fbx:
    /// a 32 × 32 UV sphere of radius 0.6. Each hemisphere carries the whole texture width,
    /// mirrored about the X axis, so the half facing the camera shows the texture exactly once:
    /// both texture edges meet at the centre of the view and the texture's middle column falls
    /// on both rims. The seam columns are duplicated at +Z and −Z as in the reference mesh.
    /// </summary>
    internal static Mesh PreviewSphere()
    {
        if (s_previewSphere != null) return s_previewSphere;
        const int Stacks = 32, HalfSlices = 16, Columns = HalfSlices * 2 + 2;

        var vertices = new Float3[(Stacks + 1) * Columns];
        var normals = new Float3[vertices.Length];
        var uvs = new Float2[vertices.Length];
        var indices = new List<uint>(Stacks * (Columns - 1) * 6);
        for (int ring = 0; ring <= Stacks; ring++)
        {
            float v = (float)ring / Stacks;                      // 0 at the south pole
            float latitude = (v - 0.5f) * MathF.PI;
            float y = MathF.Sin(latitude), ringRadius = MathF.Cos(latitude);
            for (int column = 0; column < Columns; column++)
            {
                // Around the sphere: +Z → −X → −Z on one hemisphere, then −Z → +X → +Z on the
                // other. u runs 0 → 1 along each half, so it wraps at both seams.
                bool positiveX = column > HalfSlices;
                float turn = (column - (positiveX ? HalfSlices + 1 : 0)) / (float)HalfSlices;
                float angle = turn * MathF.PI;
                int i = ring * Columns + column;
                normals[i] = new Float3(
                    (positiveX ? 1f : -1f) * MathF.Sin(angle) * ringRadius, y,
                    (positiveX ? -1f : 1f) * MathF.Cos(angle) * ringRadius);
                vertices[i] = normals[i] * MaterialPreviewRadius;
                uvs[i] = new Float2(turn, v);
            }
        }
        // Same winding as Mesh.CreateSphere: rows run south to north and columns turn +Z → −X.
        for (int ring = 0; ring < Stacks; ring++)
            for (int column = 0; column < Columns - 1; column++)
            {
                uint a = (uint)(ring * Columns + column), b = a + Columns;
                indices.Add(a); indices.Add(b); indices.Add(a + 1);
                indices.Add(b); indices.Add(b + 1); indices.Add(a + 1);
            }

        // Vertices first: changing the vertex count resets the other vertex streams.
        var mesh = new Mesh { Vertices = vertices, Normals = normals, UV = uvs, Indices = [.. indices] };
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        return s_previewSphere = mesh;
    }

    public bool HasLiveAnimation => _previewPlaying && _previewAnimator != null;

    public void MarkPreviewDirty() => _previewDirty = true;

    /// <summary>
    /// Reset the orbit to explicit angles and re-frame the camera onto <paramref name="bounds"/>.
    /// Flat 2D subjects (sprites, spine skeletons) pass yaw/pitch 0 for a straight-on view.
    /// </summary>
    public void FrameSubject(AABB bounds, float yaw = 30f, float pitch = 20f)
    {
        _resetYaw = _orbitYaw = float.IsFinite(yaw) ? yaw % 360f : 30f;
        _resetPitch = _orbitPitch = float.IsFinite(pitch) ? Math.Clamp(pitch, -89f, 89f) : 20f;
        FitToSubject(bounds);
    }

    /// <summary>Center and fit the subject without changing its viewing direction.</summary>
    public void FrameView()
    {
        if (IsMeshUvLayout) FrameMeshUvLayout();
        else FitToSubject(ActiveMeshFrameBounds());
    }

    /// <summary>Restore the subject's initial viewing direction, center and fit.</summary>
    public void ResetView()
    {
        if (IsMeshUvLayout)
        {
            TrySetMeshUvChannel(IsMeshUvChannelAvailable(0) ? 0 : 1);
            FrameMeshUvLayout();
            return;
        }
        _orbitYaw = _resetYaw;
        _orbitPitch = _resetPitch;
        PanEnabled = false;
        if (_meshDisplayMode == MeshPreviewDisplayMode.UVChecker)
            TrySetMeshUvChannel(IsMeshUvChannelAvailable(0) ? 0 : 1);
        FrameView();
    }

    /// <param name="speed">Multiplies the turn per pixel; Unity's material preview drags turn
    /// three times faster while Shift is held.</param>
    public void OrbitView(Float2 delta, float speed = 1f)
    {
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y)) return;
        if (IsMeshUvLayout) { PanMeshUvLayout(delta); return; }
        float degreesPerPixel = _materialPreview
            ? MaterialPreviewDragDegrees / Math.Max(1, Math.Min(Width, Height))
            : 0.5f;
        degreesPerPixel *= float.IsFinite(speed) ? Math.Clamp(speed, 0f, MaterialPreviewFastDragMultiplier) : 1f;
        _orbitYaw = (_orbitYaw + (delta.X % 720f) * degreesPerPixel) % 360f;
        _orbitPitch = Math.Clamp(_orbitPitch + Math.Clamp(delta.Y, -360f, 360f) * degreesPerPixel, -89f, 89f);
        UpdateCameraPosition();
    }

    public void PanView(Float2 delta)
    {
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y)) return;
        if (IsMeshUvLayout) { PanMeshUvLayout(delta); return; }
        if (_materialPreview) return;   // Unity's material preview has no pan or zoom.
        float unitsPerPixel = 2f * _orbitDistance * MathF.Tan(_camera.FieldOfView * MathF.PI / 360f)
            / Math.Max(1, Height);
        // Use the actual camera basis: its local +X depends on LookRotation's handedness.
        _orbitTarget += (-_cameraGo.Transform.Right * Math.Clamp(delta.X, -10000f, 10000f)
            + _cameraGo.Transform.Up * Math.Clamp(delta.Y, -10000f, 10000f)) * unitsPerPixel;
        float limit = MathF.Max(50f, Float3.Length(_frameBounds.Size) * 100f);
        Float3 offset = _orbitTarget - _frameBounds.Center;
        _orbitTarget = _frameBounds.Center + new Float3(Math.Clamp(offset.X, -limit, limit),
            Math.Clamp(offset.Y, -limit, limit), Math.Clamp(offset.Z, -limit, limit));
        UpdateCameraPosition();
    }

    public void ZoomView(float delta)
    {
        if (!float.IsFinite(delta)) return;
        if (IsMeshUvLayout) { ZoomMeshUvLayout(delta); return; }
        if (_materialPreview) return;
        float radius = MathF.Max(0.01f, Float3.Length(_frameBounds.Size) * 0.5f);
        _orbitDistance = Math.Clamp(_orbitDistance * MathF.Pow(0.9f, Math.Clamp(delta, -100f, 100f)),
            MathF.Max(0.01f, radius * 0.02f), MathF.Max(50f, radius * 200f));
        UpdateCameraPosition();
    }

    /// <summary>Resize the preview render target.</summary>
    public void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        if (Width == width && Height == height) return;
        float oldFit = CalculateSubjectFrameDistance((float)Width / Math.Max(1, Height));
        Width = width;
        Height = height;
        if (IsMeshUvLayout)
        {
            UpdateMeshUvLayoutProjection();
            EnsureRT();
            MarkPreviewDirty();
            return;
        }
        float newFit = CalculateSubjectFrameDistance((float)Width / Height);
        _orbitDistance *= newFit / oldFit;
        if (_materialPreview) _camera.FieldOfView = MaterialPreviewFieldOfView(PreviewHeightOverWidth());
        UpdateCameraPosition();
        EnsureRT();
        _previewDirty = true;
    }

    /// <summary>
    /// Draw the preview into a Paper element area. Returns true if hovered.
    /// </summary>
    public void DrawPreview(Paper paper, string id, float width, float height)
    {
        RefreshMaterialPreviewColors();
        RefreshMaterialPreviewTextures();
        RefreshMaterialPreviewState();
        RefreshMeshWireframe();
        RefreshMeshDisplayMode();
        Resize((int)width, (int)height);
        _hovered = IsPointerOverLastPreview(paper);
        if (ShouldRenderPreview(_previewDirty, _hovered, HasLiveAnimation))
            Render();

        if (_rt == null || _rt.MainTexture == null) return;

        paper.Box(id)
            .Size(width, height)
            .BackgroundColor(System.Drawing.Color.FromArgb(255, 38, 38, 42))
            .Rounded(4)
            .StopEventPropagation()
            .OnDragging((e) => {
                bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
                if (_materialPreview)
                    OrbitView(e.Delta, shift ? MaterialPreviewFastDragMultiplier : 1f);
                else if (PanEnabled || shift)
                    PanView(e.Delta);
                else OrbitView(e.Delta);
            })
            .OnScroll(e => { if (!_materialPreview) ZoomView(e.Delta); })
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
            {
                float rx = (float)r.Min.X;
                float ry = (float)r.Min.Y;
                float rw = (float)r.Size.X;
                float rh = (float)r.Size.Y;

                // Camera target orientation depends on the raster backend.
                canvas.SetBrushTexture(_rt.MainTexture);
                canvas.SetBrushTextureTransform(
                    RenderTargetPreview.Transform(rx, ry, rw, rh));
                canvas.RoundedRectFilled(rx, ry, rw, rh, 4, 4, 4, 4, new Color32(255, 255, 255, 255));
                canvas.ClearBrushTexture();
                _lastPreviewX = rx;
                _lastPreviewY = ry;
                _lastPreviewW = rw;
                _lastPreviewH = rh;
            }));
    }

    private bool IsPointerOverLastPreview(Paper paper)
    {
        if (_lastPreviewW <= 0f || _lastPreviewH <= 0f) return false;
        double px = paper.PointerPos.X;
        double py = paper.PointerPos.Y;
        return px >= _lastPreviewX && px <= _lastPreviewX + _lastPreviewW
            && py >= _lastPreviewY && py <= _lastPreviewY + _lastPreviewH;
    }

    /// <summary>
    /// Resets the root transform of <paramref name="subject"/>, measures its world-space mesh
    /// bounds (children included), then scales + translates the root so the aggregate bounds
    /// fit inside a unit cube centered at the origin. Robust to hierarchies whose root has a
    /// saved non-identity transform (e.g. prefabs) the reset ensures the bounds we measure
    /// are in the same frame we then apply the normalization into.
    /// </summary>
    private AABB NormalizeSubjectToUnitCube(GameObject subject)
    {
        // Preview setup is a one-shot editor operation. Streaming refs must be resolved before
        // measuring bounds and drawing the static texture; later completion alone won't dirty it.
        PrepareSubjectAssets(subject);

        // Reset position/scale for a clean measurement frame, but KEEP the root's authored
        // rotation: model FBX roots carry the Z-up→Y-up orientation correction, and zeroing it
        // made every model preview lie face-down on the floor. The bounds below are measured
        // through the children's world matrices, so the authored rotation is already included.
        subject.Transform.Position = Float3.Zero;
        subject.Transform.LocalScale = Float3.One;

        AABB bounds;
        var meshRenderer = subject.GetComponent<MeshRenderer>();
        var skinnedRenderer = subject.GetComponent<SkinnedMeshRenderer>();

        // Fast path for single-MeshRenderer subjects (SetupForMesh case): use the mesh's own
        // bounds directly, since there is no child hierarchy to walk and world == local at this
        // point thanks to the identity reset above. If cached bounds are uncomputed on a mesh
        // with vertices, compute them from vertex positions so preview framing cannot degenerate.
        if (meshRenderer != null && meshRenderer.Mesh.Res != null && subject.Children.Count == 0)
            bounds = ResolveMeshPreviewBounds(meshRenderer.Mesh.Res);
        else if (skinnedRenderer != null && skinnedRenderer.SharedMesh.Res != null && subject.Children.Count == 0)
            bounds = ResolveMeshPreviewBounds(skinnedRenderer.SharedMesh.Res);
        else
            bounds = ComputeHierarchyBounds(subject);

        float maxExtent = MathF.Max(MathF.Max(bounds.Size.X, bounds.Size.Y), bounds.Size.Z);
        if (!IsValidFrameBounds(bounds) || maxExtent <= 0.001f)
            return AABB.FromCenterAndSize(Float3.Zero, Float3.One); // no visuals: leave at identity

        float scale = 1f / maxExtent;
        subject.Transform.LocalScale = new Float3(scale, scale, scale);
        subject.Transform.Position = -bounds.Center * scale;
        return AABB.FromCenterAndSize(Float3.Zero, bounds.Size * scale);
    }

    internal static AABB ResolveMeshPreviewBounds(Mesh mesh)
    {
        AABB bounds = mesh.bounds;
        float maxExtent = MathF.Max(MathF.Max(bounds.Size.X, bounds.Size.Y), bounds.Size.Z);
        if (IsValidFrameBounds(bounds) && maxExtent > 0.001f)
            return bounds;

        if (mesh.isReadable && mesh.Vertices is { Length: > 0 } verts)
        {
            Float3 min = new(float.MaxValue);
            Float3 max = new(float.MinValue);
            for (int i = 0; i < verts.Length; i++)
            {
                Float3 v = verts[i];
                if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)) continue;
                min = Maths.Min(min, v);
                max = Maths.Max(max, v);
            }
            if (min.X <= max.X)
                return new AABB(min, max);
        }

        return bounds;
    }

    private void PrepareSubjectAssets(GameObject subject)
    {
        foreach (var renderer in subject.GetComponents<MeshRenderer>())
        {
            PrepareAsset(ref renderer.Mesh);
            PrepareMaterials(renderer.Materials);
        }
        foreach (var renderer in subject.GetComponents<SkinnedMeshRenderer>())
        {
            PrepareAsset(ref renderer.SharedMesh);
            PrepareMaterials(renderer.Materials);
        }
        var children = subject.Children;
        for (int i = 0; i < children.Count; i++) PrepareSubjectAssets(children[i]);
    }

    private void PrepareMaterials(System.Collections.Generic.List<AssetRef<Material>> materials)
    {
        for (int i = 0; i < materials.Count; i++)
        {
            var reference = materials[i];
            PrepareAsset(ref reference);
            PrepareMaterialAssets(reference.ResWeak);
        }
    }

    private void PrepareMaterialAssets(Material? material)
    {
        if (material == null) return;
        PinPreviewAsset(material.AssetID);
        var shader = material.ShaderRef;
        PrepareAsset(ref shader);
        var declarations = shader.ResWeak?.PropertyArray;
        if (declarations != null)
            for (int i = 0; i < declarations.Length; i++)
                if (declarations[i].PropertyType == XEngine.Runtime.Rendering.Shaders.ShaderPropertyType.Texture2D)
                {
                    var texture = new AssetRef<Texture2D>(declarations[i].Texture2DValue);
                    PrepareAsset(ref texture);
                }
        var properties = material._properties;
        foreach (string name in properties.EnumerateNames())
        {
            var texture = properties.GetTextureRef(name); PrepareAsset(ref texture);
            var texture3D = properties.GetTexture3DRef(name); PrepareAsset(ref texture3D);
            var textureArray = properties.GetTexture2DArrayRef(name); PrepareAsset(ref textureArray);
            var cubemap = properties.GetTextureCubeRef(name); PrepareAsset(ref cubemap);
        }
    }

    private void PrepareAsset<T>(ref AssetRef<T> reference) where T : EngineObject
    {
        PinPreviewAsset(reference.AssetID);
        reference.EnsureLoaded();
    }

    private void PinPreviewAsset(Guid id)
    {
        Guid family = AssetDatabase.LockToOwner(id, _previewAssetOwner);
        if (family != Guid.Empty) _previewAssetLocks.Add(family);
    }

    private void ClearSubject()
    {
        _colorPreviewMaterial = null;
        _materialColors.Clear();
        _materialTextures.Clear();
        ClearAnimationBindingMessage();
        _previewAnimator = null;
        _previewClipPlayable = null;
        _previewBlendTree = null;
        _previewPlaying = false;
        _previewDirty = true;
        _hasSkinnedAvatar = false;
        _previewClipName = "";
        _resetYaw = _orbitYaw = 30f;
        _resetPitch = _orbitPitch = 20f;
        _frameDistanceScale = 1f;
        PanEnabled = false;
        _camera.ClearColor = Game.FrameClearColor(isEditor: true);
        _camera.FieldOfView = 35f;
        _camera.NearClipPlane = .01f;
        _camera.FarClipPlane = 100f;
        _linearPreviewOutput = false;
        if (_rt != null) _rt.MainTexture.Srgb = true;
        _modelLighting = false;
        _materialPreview = false;
        if (_fillLightGo != null) _fillLightGo.Enabled = false;
        _light.Color = Color.White;
        _light.Intensity = 1f;
        _lightGo.Transform.Rotation = DefaultKeyRotation;
        _scene.Ambient = _defaultAmbient;

        _meshWireframe?.Dispose();
        _meshWireframe = null;
        _meshWireframeSource = null;
        _meshWireframeUnavailable = "";
        ClearMeshDisplayMode();
        if (_subjectGo != null)
        {
            ReleaseSubjectRenderResources(_subjectGo);
            _subjectGo.Dispose();
            _subjectGo = null;
        }
        _ownedMeshMaterial?.Dispose();
        _ownedMeshMaterial = null;
        if (_subjectFrame != null)
        {
            _scene.Remove(_subjectFrame);
            _subjectFrame.Dispose();
            _subjectFrame = null;
        }
        foreach (Guid family in _previewAssetLocks)
            AssetDatabase.ReleaseOwnerLock(family, _previewAssetOwner);
        _previewAssetLocks.Clear();
    }

    private static void ReleaseSubjectRenderResources(GameObject subject)
    {
        // Edit-mode OnDisable is gated, and disabled descendants may never have
        // enabled at all. Retire only renderer-owned transient textures here;
        // shared mesh/material assets remain owned by the asset backend.
        foreach (var component in subject.GetComponents())
            if (component is SkinnedMeshRenderer skin) skin.ReleaseRenderResources();
        foreach (var child in subject.Children)
            ReleaseSubjectRenderResources(child);
    }

    internal void RefreshMeshWireframe(bool force = false)
    {
        var source = _meshWireframeSource;
        if (source == null || _subjectGo == null) return;
        if (!force && !source.IsDisposed && source.Version == _meshWireframeVersion) return;
        _meshWireframe?.Dispose();
        _meshWireframe = null;
        if (source.IsDisposed)
        {
            _meshWireframeSource = null;
            _meshWireframeUnavailable = "Mesh data is unavailable.";
        }
        else
        {
            _meshWireframeVersion = source.Version;
            _meshWireframe = MeshPreviewWireframe.Create(source, _subjectGo, out _meshWireframeUnavailable);
            if (_meshWireframe != null) _meshWireframe.Object.Enabled = _showMeshWireframe;
        }
        if (IsMeshBlendShape || IsMeshUvLayout) ApplyMeshDisplayGeometry();
        MarkPreviewDirty();
    }

    private void FitToSubject(AABB bounds)
    {
        bounds = SanitizeFrameBounds(bounds);
        _frameBounds = bounds;
        _orbitTarget = bounds.Center;
        _orbitDistance = CalculateSubjectFrameDistance((float)Width / Math.Max(1, Height));
        UpdateCameraPosition();
    }

    private float CalculateSubjectFrameDistance(float aspect)
    {
        // Unity keeps the material camera at one distance; the field of view follows the aspect.
        if (_materialPreview) return MaterialPreviewDistance * _frameDistanceScale;
        float fit = CalculateCornerFrameDistance(_frameBounds, _orbitYaw, _orbitPitch,
            _camera.FieldOfView, aspect, _modelLighting ? 1f : 1.1f);
        // Unity's imported-model home uses a bounding sphere at 3.8 radii. Retain the
        // corner fit as a floor so a narrow Inspector cannot crop the model or weapons.
        if (_modelLighting)
            fit = MathF.Max(fit, Float3.Length(_frameBounds.Size) * .5f * 3.8f);
        return fit * _frameDistanceScale;
    }

    internal static float CalculateFrameDistance(AABB bounds, float yaw, float pitch, float fieldOfView, float aspect)
        => CalculateCornerFrameDistance(bounds, yaw, pitch, fieldOfView, aspect, 1.1f);

    private static float CalculateCornerFrameDistance(AABB bounds, float yaw, float pitch, float fieldOfView,
        float aspect, float margin)
    {
        bounds = SanitizeFrameBounds(bounds);
        yaw = float.IsFinite(yaw) ? yaw % 360f : 30f;
        pitch = float.IsFinite(pitch) ? Math.Clamp(pitch, -89f, 89f) : 20f;
        fieldOfView = float.IsFinite(fieldOfView) ? Math.Clamp(fieldOfView, 1f, 179f) : 35f;
        aspect = float.IsFinite(aspect) ? Math.Clamp(aspect, 0.001f, 1000f) : 1f;
        GetViewBasis(yaw, pitch, out Float3 away, out Float3 right, out Float3 up);
        float tanV = MathF.Tan(fieldOfView * MathF.PI / 360f) / margin;
        float tanH = tanV * MathF.Max(0.001f, aspect);
        Float3 half = bounds.Size * 0.5f;
        float distance = 0.05f;
        // Solve perspective constraints for all eight corners, including their depth.
        // Using only maxDim ignored aspect, depth and the actual normalized proportions.
        for (int i = 0; i < 8; i++)
        {
            Float3 corner = new((i & 1) == 0 ? -half.X : half.X,
                (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z);
            float depth = Float3.Dot(corner, away);
            distance = MathF.Max(distance, depth + MathF.Max(MathF.Abs(Float3.Dot(corner, right)) / tanH,
                MathF.Abs(Float3.Dot(corner, up)) / tanV));
        }
        return distance;
    }

    private static AABB SanitizeFrameBounds(AABB bounds)
        => IsValidFrameBounds(bounds) ? bounds : AABB.FromCenterAndSize(Float3.Zero, Float3.One);

    private static bool IsValidFrameBounds(AABB bounds)
    {
        Float3 center = bounds.Center, size = bounds.Size;
        return float.IsFinite(center.X) && float.IsFinite(center.Y) && float.IsFinite(center.Z)
            && float.IsFinite(size.X) && float.IsFinite(size.Y) && float.IsFinite(size.Z)
            && size.X >= 0f && size.Y >= 0f && size.Z >= 0f
            && float.IsFinite(Float3.Length(size));
    }

    private static void GetViewBasis(float yaw, float pitch, out Float3 away, out Float3 right, out Float3 up)
    {
        float y = yaw * MathF.PI / 180f, p = pitch * MathF.PI / 180f;
        away = new Float3(MathF.Cos(p) * MathF.Sin(y), MathF.Sin(p), MathF.Cos(p) * MathF.Cos(y));
        right = new Float3(MathF.Cos(y), 0f, -MathF.Sin(y));
        up = new Float3(-MathF.Sin(p) * MathF.Sin(y), MathF.Cos(p), -MathF.Sin(p) * MathF.Cos(y));
    }

    private void UpdateCameraPosition()
    {
        float yawRad = _orbitYaw * MathF.PI / 180f;
        float pitchRad = _orbitPitch * MathF.PI / 180f;

        Float3 offset = new Float3(
            MathF.Cos(pitchRad) * MathF.Sin(yawRad),
            MathF.Sin(pitchRad),
            MathF.Cos(pitchRad) * MathF.Cos(yawRad)
        ) * _orbitDistance;

        Float3 camPos = _orbitTarget + offset;
        _cameraGo.Transform.Position = camPos;

        Float3 dir = Float3.Normalize(_orbitTarget - camPos);
        if (Float3.LengthSquared(dir) > 0.0001f)
            _cameraGo.Transform.Rotation = Quaternion.LookRotation(dir, Float3.UnitY);
        if (_modelLighting)
        {
            // Center depth also accounts for a panned pivot after orbiting. A sphere
            // contains every corner; the reference's 1.1 margin keeps clipping stable.
            float radius = MathF.Max(.0001f, Float3.Length(_frameBounds.Size) * .55f);
            float centerDepth = Float3.Dot(_frameBounds.Center - camPos, _cameraGo.Transform.Forward);
            _camera.NearClipPlane = MathF.Max(.01f, centerDepth - radius);
            _camera.FarClipPlane = MathF.Max(_camera.NearClipPlane + .01f, centerDepth + radius);
        }
        else if (_materialPreview)
        {
            // Unity's preview camera clips at 2 and 10 around its fixed distance of 5.
            _camera.NearClipPlane = MaterialPreviewNearClip;
            _camera.FarClipPlane = MaterialPreviewFarClip;
        }
        else
            _camera.FarClipPlane = MathF.Max(100f, _orbitDistance + Float3.Length(_frameBounds.Size) * 2f);
        // Static previews update both lights only when setup or navigation changes the view.
        if (_modelLighting)
        {
            _lightGo.Transform.Rotation = _cameraGo.Transform.Rotation * ModelKeyOffset;
            _fillLightGo!.Transform.Rotation = _cameraGo.Transform.Rotation * ModelFillOffset;
        }
        else if (_materialPreview)
        {
            _lightGo.Transform.Rotation = _cameraGo.Transform.Rotation * _materialKeyOffset;
            _fillLightGo!.Transform.Rotation = _cameraGo.Transform.Rotation * ModelFillOffset;
        }
        _previewDirty = true;
    }

    private void EnsureRT()
    {
        _rt?.Dispose();
        _rt = new RenderTexture(Width, Height, true, new[] { TextureImageFormat.Color4b });
        _rt.MainTexture.Srgb = !_linearPreviewOutput;
        _rt.MainTexture.IgnoreAlphaInUi = true;
        _camera.Target = _rt;
    }

    private void SetLinearPreviewOutput(Color background)
    {
        _linearPreviewOutput = true;
        if (_rt != null) _rt.MainTexture.Srgb = false;
        _camera.ClearColor = background;
    }

    private static Color LinearBackground(byte gray)
    {
        float value = gray / 255f;
        value = value <= .04045f ? value / 12.92f : MathF.Pow((value + .055f) / 1.055f, 2.4f);
        return new Color(value, value, value, 1f);
    }

    private static Color LinearPreviewLight(Color color)
    {
        static float Decode(float value)
            => value <= .04045f ? value / 12.92f : MathF.Pow((value + .055f) / 1.055f, 2.4f);
        return new Color(Decode(color.R), Decode(color.G), Decode(color.B), color.A);
    }

    /// <summary>
    /// Compute bounds by walking the GO hierarchy for all MeshRenderer and SkinnedMeshRenderer components.
    /// </summary>
    private static AABB ComputeHierarchyBounds(GameObject root)
    {
        Float3 min = new Float3(float.MaxValue);
        Float3 max = new Float3(float.MinValue);
        bool found = false;

        CollectBoundsRecursive(root, ref min, ref max, ref found);

        if (!found)
            return AABB.FromCenterAndSize(Float3.Zero, Float3.One);

        return new AABB(min, max);
    }

    private static void CollectBoundsRecursive(GameObject go, ref Float3 min, ref Float3 max, ref bool found)
    {
        // Check MeshRenderer
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            var mesh = mr.Mesh.Res;
            if (mesh != null)
            {
                var worldBounds = mesh.bounds.TransformBy(go.Transform.LocalToWorldMatrix);
                min = new Float3(MathF.Min(min.X, worldBounds.Min.X), MathF.Min(min.Y, worldBounds.Min.Y), MathF.Min(min.Z, worldBounds.Min.Z));
                max = new Float3(MathF.Max(max.X, worldBounds.Max.X), MathF.Max(max.Y, worldBounds.Max.Y), MathF.Max(max.Z, worldBounds.Max.Z));
                found = true;
            }
        }

        // Check SkinnedMeshRenderer
        var smr = go.GetComponent<SkinnedMeshRenderer>();
        if (smr != null)
        {
            var mesh = smr.SharedMesh.Res;
            if (mesh != null)
            {
                var worldBounds = mesh.bounds.TransformBy(go.Transform.LocalToWorldMatrix);
                min = new Float3(MathF.Min(min.X, worldBounds.Min.X), MathF.Min(min.Y, worldBounds.Min.Y), MathF.Min(min.Z, worldBounds.Min.Z));
                max = new Float3(MathF.Max(max.X, worldBounds.Max.X), MathF.Max(max.Y, worldBounds.Max.Y), MathF.Max(max.Z, worldBounds.Max.Z));
                found = true;
            }
        }

        foreach (var child in go.Children)
            CollectBoundsRecursive(child, ref min, ref max, ref found);
    }

    public void Dispose()
    {
        ClearSubject();
        _rt?.Dispose();
        _rt = null;

        // Disposes every GameObject still in the scene (camera + light), not just disables it.
        _scene.Dispose();
    }
}
