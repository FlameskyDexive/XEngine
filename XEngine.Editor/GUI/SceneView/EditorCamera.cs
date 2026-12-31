using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>
/// Editor camera controller with orbit, pan, zoom, and FPS navigation modes.
/// Manages a hidden runtime Camera that renders the scene to a RenderTexture.
/// </summary>
/// <summary>
/// Cursor lock context for the scene view, locks to the center of the scene panel.
/// Paper-logical coordinates are converted to OS/winSize space using the same scale as
/// <c>EditorApplication.GetPaperMousePosition</c> (content scale × user scale).
/// </summary>
public class SceneViewLockContext : CursorLockContext
{
    public SceneViewLockContext()
    {
        SuppressLockToast = true;
    }

    /// <summary>Panel origin in Paper-logical coordinates.</summary>
    public Float2 PanelOrigin;
    /// <summary>Panel size in Paper-logical coordinates.</summary>
    public Float2 PanelSize;

    public override Int2 GetLockCenter()
    {
        var fb = Window.InternalWindow.FramebufferSize;
        var win = Window.InternalWindow.Size;
        float cs = Math.Max(0.01f, Window.ContentScale);
        float us = Math.Max(0.01f, EditorTheme.UserScale);
        float csFbWin = win.X > 0 ? (float)fb.X / win.X : 1f;
        // Inverse of paper = win * csFbWin / (cs * us).
        float scale = csFbWin > 0 ? (cs * us) / csFbWin : 1f;
        float centerX = (PanelOrigin.X + PanelSize.X / 2) * scale;
        float centerY = (PanelOrigin.Y + PanelSize.Y / 2) * scale;
        return new Int2((int)centerX, (int)centerY);
    }
}

public class EditorCamera : IDisposable
{
    private GameObject _cameraObject;
    private Camera _camera;
    private RenderTexture? _renderTarget;
    private uint _pendingTargetWidth;
    private uint _pendingTargetHeight;
    private double _pendingTargetSince;
    private SceneViewLockContext _lockContext = new();
    private bool _lookLocked;
    private readonly SceneLookInput _sceneLook = new();
    private readonly WeakReference<Scene> _renderScene = new(null!);

    // Camera state
    private Float3 _position = new Float3(0, 5, -15);
    private float _yaw = 0f;
    private float _pitch = 15f;
    private float _moveSpeed = 5f;
    private double _speedChangedTime;
    private bool _is2DMode;
    private bool _hasSaved3DPose;
    private Float3 _saved3DPosition;
    private float _saved3DYaw;
    private float _saved3DPitch;
    private float _saved3DOrbitDistance;
    private Float3 _saved3DOrbitPivot;

    /// <summary>Current fly speed.</summary>
    public float MoveSpeed => _moveSpeed;

    /// <summary>Time (UnscaledTotalTime) when move speed last changed via scroll. Used for HUD indicators.</summary>
    public double SpeedChangedTime => _speedChangedTime;

    // Orbit distance and canonical SceneView pivot (Unity invariant: _position = _orbitPivot - Forward * _orbitDistance).
    internal const float MinOrbitDistance = 0.1f;
    internal const float MaxOrbitDistance = 100_000f;
    internal const float MaxClipExtent = 1_000_000f;
    internal const float MaxNavigationDeltaSeconds = 0.05f;

    private enum NavigationMode
    {
        None = 0,
        Orbit = 1,
        Pan = 2,
        FlyLook = 3,
        DollyZoom = 4,
        WaitRmbRelease = 5,
    }

    private float _orbitDistance = 10f;
    private Float3 _orbitPivot;
    private NavigationMode _navMode = NavigationMode.None;
    private bool _suppressNextViewportClick;

    public bool IsLookLocked => _lookLocked;
    public bool IsNavigating => _navMode != NavigationMode.None;
    public bool IsOrbiting => _navMode == NavigationMode.Orbit;
    public Float3 Pivot => _orbitPivot;
    public float OrbitDistance => _orbitDistance;

    /// <summary>Consumes and clears the post-navigation click-suppression flag (prevents Alt-up-before-LMB-up from picking).</summary>
    internal bool ConsumeSuppressViewportClick()
    {
        if (!_suppressNextViewportClick) return false;
        _suppressNextViewportClick = false;
        return true;
    }

    private int _poseVersion;

    /// <summary>Bumps whenever the editor camera moves, so a Scene view that caches its RT knows to redraw.</summary>
    public int PoseVersion => _poseVersion;
    public bool ShowGizmos { get; set; } = true;
    /// <summary>Keeps the active Edit Collider wireframe visible when scene gizmos are toggled off.</summary>
    public bool ForceActiveColliderGizmo { get; set; }
    public bool ShowGrid { get; set; } = true;
    private float _gridSize = 1f;
    /// <summary>Compatibility scalar; assigning it refreshes the linked legacy grid parameters.</summary>
    public float GridSize
    {
        get => _gridSize;
        set
        {
            _gridSize = float.IsFinite(value) && value > 0f
                ? Math.Clamp(value, EditorGridParameters.MinimumCellSize, EditorGridParameters.MaximumCellSize)
                : 1f;
            EditorGrid = new EditorGridParameters(_gridSize);
        }
    }
    /// <summary>Per-view grid values, kept separate from the shared default material.</summary>
    public EditorGridParameters EditorGrid { get; set; } = new(1f);
    /// <summary>Scene draw mode forwarded into <see cref="RenderingData.DebugView"/>.</summary>
    public DebugViewMode DebugView { get; set; } = DebugViewMode.Shaded;
    public bool SceneLightingEnabled { get; set; } = true;
    private SceneDefaultLighting? _defaultLighting;

    /// <summary>★ M7 — Objects the pipeline should ring with the selection outline. Null = no outline.</summary>
    public IReadOnlyList<GameObject>? SelectionOutlineTargets { get; set; }

    /// <summary>★ M7 — Outline colour; the pipeline falls back to Unity's orange when unset.</summary>
    public Vector.Color SelectionOutlineColor { get; set; } = new(1f, 0.45f, 0f, 1f);

    public Camera Camera => _camera;
    public RenderTexture? RenderTarget => _renderTarget;
    public Float3 Position => _position;
    public float Yaw => _yaw;
    public float Pitch => _pitch;
    public Float3 Forward => _cameraObject.Transform.Forward;

    /// <summary>Set the camera position directly while maintaining the pivot invariant.</summary>
    public void SetPosition(Float3 position)
    {
        _position = position;
        _orbitPivot = _position + GetForwardFromAngles() * _orbitDistance;
        UpdateTransform();
    }

    /// <summary>Restore full navigation state (position + yaw/pitch). Pitch is unwrapped and clamped.</summary>
    public void SetPose(Float3 position, float yaw, float pitch)
    {
        _position = position;
        _yaw = yaw;
        _pitch = NormalizePitch(pitch);
        _orbitPivot = _position + GetForwardFromAngles() * _orbitDistance;
        SyncClipPlanes();
        UpdateTransform();
    }

    /// <summary>Align the SceneView camera to a world-space position and forward direction (Unity Move View To).</summary>
    public void MoveViewTo(Float3 position, Float3 worldForward)
    {
        Float3 dir = Float3.LengthSquared(worldForward) > 1e-8f
            ? Float3.Normalize(worldForward)
            : GetForwardFromAngles();
        _position = position;
        _yaw = MathF.Atan2(dir.X, dir.Z) * (180f / MathF.PI);
        _pitch = Math.Clamp(MathF.Asin(Math.Clamp(-dir.Y, -1f, 1f)) * (180f / MathF.PI), -89f, 89f);
        _orbitPivot = _position + GetForwardFromAngles() * _orbitDistance;
        SyncClipPlanes();
        UpdateTransform();
    }

    /// <summary>Shifts both camera position and pivot by <paramref name="delta"/> (used by Shift+F locked target tracking).</summary>
    public void TranslatePivot(Float3 delta)
    {
        if (Float3.LengthSquared(delta) < 1e-10f) return;
        _position += delta;
        _orbitPivot += delta;
        UpdateTransform();
    }

    private static float NormalizePitch(float pitch)
    {
        if (!float.IsFinite(pitch)) return 0f;
        float p = pitch % 360f;
        if (p > 180f) p -= 360f;
        else if (p < -180f) p += 360f;
        return Math.Clamp(p, -89f, 89f);
    }

    public EditorCamera()
    {
        _cameraObject = new GameObject("EditorCamera");
        _cameraObject.Enabled = true;
        _cameraObject.HideFlags = HideFlags.HideAndDontSave | HideFlags.NoGizmos;

        _camera = _cameraObject.AddComponent<Camera>();
        _camera.FieldOfView = 60f;
        _camera.NearClipPlane = 0.1f;
        _camera.FarClipPlane = 1000f;
        _orbitPivot = _position + GetForwardFromAngles() * _orbitDistance;
        SyncClipPlanes();
        _camera.ClearFlags = CameraClearFlags.SolidColor;
        _camera.ClearColor = new Color(0.22f, 0.22f, 0.22f, 1f);

        UpdateTransform();
    }

    /// <summary>
    /// Ensure the render target matches the given size.
    /// </summary>
    public void EnsureRenderTarget(uint width, uint height)
    {
        if (width == 0 || height == 0) return;

        if (_renderTarget != null && _renderTarget.Width == width && _renderTarget.Height == height)
        {
            _pendingTargetWidth = 0;
            _pendingTargetHeight = 0;
            return;
        }

        if (_renderTarget != null)
        {
            if (_pendingTargetWidth != width || _pendingTargetHeight != height)
            {
                _pendingTargetWidth = width;
                _pendingTargetHeight = height;
                _pendingTargetSince = Time.UnscaledTotalTime;
                return;
            }

            if (Time.UnscaledTotalTime - _pendingTargetSince < 0.12)
                return;
        }

        if (_renderTarget != null)
            Graphics.DeferDispose(_renderTarget);
        _renderTarget = new RenderTexture(
            (int)width, (int)height, true,
            new[] { TextureImageFormat.Color4b });
        _renderTarget.SetDebugName("Scene view");

        _pendingTargetWidth = 0;
        _pendingTargetHeight = 0;
        _camera.Target = _renderTarget;
    }

    /// <summary>
    /// Whether to copy image effects from the scene's main camera onto the editor camera.
    /// </summary>
    public bool UseSceneEffects { get; set; } = true;

    /// <summary>
    /// Render the scene from this camera's perspective.
    /// </summary>
    public void Render(Scene scene, bool drawUI = true)
    {
        if (_renderTarget == null) return;
        // The editor camera renders through RenderSceneOverride instead of being added to and
        // removed from the scene every frame: that churn advanced Scene.StructureVersion twice per
        // render, so every topology-keyed consumer (Hierarchy model, structure-version caches)
        // saw a changed scene on every frame. Five-round measurement of the whole-list Hierarchy
        // with and without the churn (legacy vs legacy-stable) is recorded in
        // docs/benchmarks/editor-performance/2026-09-14-incremental-ui-n4/perf-rounds.
        if (!_renderScene.TryGetTarget(out var previousScene) || !ReferenceEquals(previousScene, scene))
        {
            ReleaseSceneReferences();
            _renderScene.SetTarget(scene);
            _camera.OnEnable();
        }

        // Scene view always owns the full target. A leaked game-camera Viewrect would
        // letterbox the blit and leave a clear-color band on the unused edge.
        _camera.Viewrect = new Rect(0f, 0f, 1f, 1f);
        SyncClipPlanes();

        // Copy image effects from the scene's main camera (if enabled)
        if (UseSceneEffects)
            CopySceneEffects(scene);
        else
        {
            if (_camera.Effects.Count > 0)
                _camera.Effects.Clear();
            _lastEffectsApplied = false;
        }

        // Update camera pixel dimensions
        _camera.UpdateRenderData();

        // Build rendering data
        var renderData = CreateRenderingData(drawUI);

        // Render
        var pipeline = _camera.Pipeline ?? StandardRenderPipeline.Default;
        pipeline.RenderScene(_camera, scene, renderData);
    }

    internal RenderingData CreateRenderingData(bool drawUI)
    {
        var renderData = new RenderingData
        {
            DisplayGizmos = ShowGizmos || ForceActiveColliderGizmo,
            DisplayGrid = ShowGrid,
            EditorGrid = EditorGrid,
            IsSceneView = true,
            RenderAllManagedScenes = !PrefabEditingMode.IsEditing,
            PublishTargetColorEncoding = true,
            DebugView = DebugView,
            SkipUI = !drawUI,
            SelectionOutlineTargets = SelectionOutlineTargets,
            SelectionOutlineColor = SelectionOutlineColor,
            AllowPostProcessing = UseSceneEffects,
            AllowGlobalIllumination = SceneLightingEnabled && UseSceneEffects,
        };

        if (!SceneLightingEnabled)
        {
            _defaultLighting ??= new SceneDefaultLighting(_camera.InstanceID);
            _defaultLighting.Apply(_camera, ref renderData);
        }
        return renderData;
    }

    // Cached cloned effects for the editor camera. Persistent across frames so
    // temporal effects (TAA, motion blur) keep their history buffers intact.
    private readonly List<ImageEffect> _clonedEffects = new();
    private readonly List<ImageEffect> _sourceEffectsScratch = new(4);
    private readonly List<Camera> _sceneCamerasScratch = new(4);
    private Camera? _lastSceneCamera;
    private long _lastEffectSyncSceneEditVersion = -1;
    private long _lastEffectSyncStructureVersion = -1;
    private bool _lastEffectsApplied;
    internal int EffectDeserializeSyncCount { get; private set; }

    /// <summary>
    /// Drop references to scene-derived objects: the cached scene <see cref="Camera"/> and the
    /// cloned <see cref="ImageEffect"/> instances (which can be user-script types). These persist
    /// across frames, so they must be released before a script hot-reload unloads the ALC.
    /// </summary>
    public void ReleaseSceneReferences()
    {
        _camera.OnDisable();
        _renderScene.SetTarget(null!);
        DisposeClonedEffects();
        _camera.Effects.Clear();
        _sourceEffectsScratch.Clear();
        _sceneCamerasScratch.Clear();
        _lastSceneCamera = null;
        _lastEffectSyncSceneEditVersion = -1;
        _lastEffectSyncStructureVersion = -1;
        _lastEffectsApplied = false;
    }

    /// <summary>
    /// Sync image effects from the scene's main camera. Clones effect instances on first
    /// use or when the effect list changes, then uses DeserializeInto only when scene edit
    /// or topology versions advance (or during Play Mode) so Edit Mode camera orbits run with
    /// zero serialization and zero allocations while preserving internal state (TAA history, etc.).
    /// </summary>
    internal void CopySceneEffects(Scene scene)
    {
        long editVersion = EditorSceneManager.ChangeVersion;
        long structureVersion = scene.StructureVersion;
        if (_lastEffectsApplied
            && !Application.IsPlaying
            && editVersion == _lastEffectSyncSceneEditVersion
            && structureVersion == _lastEffectSyncStructureVersion
            && _lastSceneCamera != null
            && !_lastSceneCamera.IsDisposed
            && _lastSceneCamera.EnabledInHierarchy
            && ReferenceEquals(_lastSceneCamera.GameObject?.Scene, scene))
        {
            _camera.HDR = _lastSceneCamera.HDR;
            return;
        }

        Camera? sceneCamera = FindSceneCamera(scene);
        if (sceneCamera == null || sceneCamera == _camera)
        {
            if (_camera.Effects.Count > 0)
                _camera.Effects.Clear();
            DisposeClonedEffects();
            _lastSceneCamera = null;
            _lastEffectSyncSceneEditVersion = -1;
            _lastEffectSyncStructureVersion = -1;
            _lastEffectsApplied = false;
            return;
        }

        // Build a filtered list of non-null effects into a reused scratch buffer (zero alloc).
        _sourceEffectsScratch.Clear();
        var cameraEffects = sceneCamera.Effects;
        for (int i = 0; i < cameraEffects.Count; i++)
        {
            ImageEffect? effect = cameraEffects[i];
            if (effect != null)
                _sourceEffectsScratch.Add(effect);
        }

        // Check if the effect list structure changed (different types, count, or camera)
        bool needsReclone = !ReferenceEquals(sceneCamera, _lastSceneCamera)
            || _sourceEffectsScratch.Count != _clonedEffects.Count;

        if (!needsReclone)
        {
            for (int i = 0; i < _sourceEffectsScratch.Count; i++)
            {
                if (_sourceEffectsScratch[i].GetType() != _clonedEffects[i].GetType())
                {
                    needsReclone = true;
                    break;
                }
            }
        }

        bool needsPropertySync = needsReclone
            || !_lastEffectsApplied
            || Application.IsPlaying
            || editVersion != _lastEffectSyncSceneEditVersion
            || structureVersion != _lastEffectSyncStructureVersion;

        if (needsReclone)
        {
            // Dispose old clones first so persistent GPU resources (TAA history,
            // adaptation buffers, etc.) are freed before creating new instances.
            DisposeClonedEffects();

            for (int i = 0; i < _sourceEffectsScratch.Count; i++)
            {
                ImageEffect effect = _sourceEffectsScratch[i];
                try
                {
                    var echo = Echo.Serializer.Serialize(effect);
                    var clone = Echo.Serializer.Deserialize(echo, effect.GetType()) as ImageEffect;
                    if (clone != null)
                        _clonedEffects.Add(clone);
                }
                catch
                {
                    // Fallback: create a blank instance
                    if (Activator.CreateInstance(effect.GetType()) is ImageEffect blank)
                        _clonedEffects.Add(blank);
                }
            }
            _lastSceneCamera = sceneCamera;
            EffectDeserializeSyncCount++;
        }
        else if (needsPropertySync)
        {
            // Sync settings into existing clones (preserves internal state like TAA history)
            for (int i = 0; i < _sourceEffectsScratch.Count; i++)
            {
                try
                {
                    var echo = Echo.Serializer.Serialize(_sourceEffectsScratch[i]);
                    Echo.Serializer.DeserializeInto(echo, _clonedEffects[i]);
                }
                catch { }
            }
            EffectDeserializeSyncCount++;
        }

        if (needsReclone || !_lastEffectsApplied || !EffectsListMatches(_camera.Effects, _clonedEffects))
        {
            _camera.Effects.Clear();
            for (int i = 0; i < _clonedEffects.Count; i++)
                _camera.Effects.Add(_clonedEffects[i]);
        }
        _camera.HDR = sceneCamera.HDR;
        _lastEffectSyncSceneEditVersion = editVersion;
        _lastEffectSyncStructureVersion = structureVersion;
        _lastEffectsApplied = true;
    }

    private static bool EffectsListMatches(List<ImageEffect> target, List<ImageEffect> source)
    {
        if (target.Count != source.Count) return false;
        for (int i = 0; i < target.Count; i++)
            if (!ReferenceEquals(target[i], source[i]))
                return false;
        return true;
    }

    /// <summary>
    /// Dispose all cloned effects so persistent GPU resources (history buffers, adaptation
    /// RTs, etc.) are properly freed.
    /// </summary>
    private void DisposeClonedEffects()
    {
        foreach (var effect in _clonedEffects)
        {
            try { effect.OnDisable(); }
            catch { }
        }
        _clonedEffects.Clear();
    }

    private Camera? FindSceneCamera(Scene scene)
    {
        // O(cameras) via Scene's enabled camera registry instead of scanning every scene GameObject.
        _sceneCamerasScratch.Clear();
        scene.CollectEnabledCameras(_sceneCamerasScratch);
        Camera? fallback = null;
        for (int i = 0; i < _sceneCamerasScratch.Count; i++)
        {
            Camera cam = _sceneCamerasScratch[i];
            GameObject? go = cam.GameObject;
            if (go == null || (go.HideFlags & HideFlags.HideAndDontSave) != 0)
                continue;
            if (go.CompareTag("Main Camera"))
                return cam;
            fallback ??= cam;
        }
        return fallback;
    }

    // ================================================================
    //  Camera Controls
    // ================================================================

    /// <summary>
    /// Process input for the editor camera. Call each frame with delta time.
    /// Right-click + mouse look, WASD to move, middle mouse to pan, scroll to zoom/speed.
    /// </summary>
    public bool ProcessInput(float dt, bool isHovered, Float2 mousePos, Float2 panelOrigin, Float2 panelSize,
        bool handToolActive = false, bool allowFocusShortcut = true)
    {
        if (_is2DMode)
            return Process2DInput(dt, isHovered, mousePos, panelOrigin, panelSize, handToolActive, allowFocusShortcut);

        float navDt = MathF.Min(MathF.Max(dt, 0f), MaxNavigationDeltaSeconds);
        bool windowFocused = Window.InternalWindow == null || Window.IsFocused;
        if (!windowFocused)
        {
            if (_lookLocked) ReleaseLookLock();
            _navMode = NavigationMode.None;
            return false;
        }

        bool altHeld = Input.IsAltPressed;
        bool lmbHeld = Input.GetMouseButton(0);
        bool rmbHeld = Input.GetMouseButton(1);
        bool mmbHeld = Input.GetMouseButton(2);
        bool lmbDown = Input.GetMouseButtonDown(0);
        bool rmbDown = Input.GetMouseButtonDown(1);
        bool mmbDown = Input.GetMouseButtonDown(2);

        if (_lookLocked && !Input.CursorLocked)
        {
            _sceneLook.End();
            _lookLocked = false;
            if (_navMode is NavigationMode.FlyLook or NavigationMode.DollyZoom)
                _navMode = NavigationMode.None;
        }

        // End active navigation gesture when its owning button/modifier ends.
        bool finishingFly = false;
        Float2 tail = Float2.Zero;
        switch (_navMode)
        {
            case NavigationMode.Orbit:
                if (!lmbHeld || !altHeld)
                {
                    // If Alt was released while LMB is still down, suppress the ensuing LMB click pick.
                    if (lmbHeld) _suppressNextViewportClick = true;
                    _navMode = NavigationMode.None;
                }
                break;

            case NavigationMode.Pan:
                if (!mmbHeld && !(handToolActive && lmbHeld && !altHeld))
                    _navMode = NavigationMode.None;
                break;

            case NavigationMode.DollyZoom:
                if (!rmbHeld)
                {
                    if (_lookLocked) ReleaseLookLock();
                    _navMode = NavigationMode.None;
                }
                else if (!altHeld)
                {
                    // Releasing Alt before RMB exits dolly zoom cleanly without snapping into FlyLook.
                    if (_lookLocked) ReleaseLookLock();
                    _navMode = NavigationMode.WaitRmbRelease;
                }
                break;

            case NavigationMode.FlyLook:
                if (!rmbHeld)
                {
                    finishingFly = _lookLocked;
                    tail = finishingFly ? _sceneLook.Finish() : Float2.Zero;
                    if (_lookLocked) ReleaseLookLock();
                    _navMode = NavigationMode.None;
                }
                break;

            case NavigationMode.WaitRmbRelease:
                if (!rmbHeld)
                    _navMode = NavigationMode.None;
                break;
        }

        if (_navMode == NavigationMode.None && !isHovered && !finishingFly)
            return false;

        _lockContext.PanelOrigin = panelOrigin;
        _lockContext.PanelSize = panelSize;

        bool consumed = false;
        bool gestureStarted = false;
        float scroll = Input.MouseWheelDelta;

        // Latch at most one mutually exclusive navigation gesture on button-down inside viewport.
        if (_navMode == NavigationMode.None && isHovered)
        {
            if (rmbDown && altHeld && !Input.CursorLocked)
            {
                _navMode = NavigationMode.DollyZoom;
                BeginLookLock(zooming: true);
                gestureStarted = true;
            }
            else if (rmbDown && !altHeld && !Input.CursorLocked)
            {
                _navMode = NavigationMode.FlyLook;
                BeginLookLock(zooming: false);
                gestureStarted = true;
            }
            else if (altHeld && lmbDown && !rmbHeld && !mmbHeld)
            {
                // Unity alignment: Alt+LMB always orbits around the SceneView's current pivot
                // without hijacking the pivot to Selection (which caused multi-hundred-meter teleports).
                _navMode = NavigationMode.Orbit;
                _suppressNextViewportClick = true;
                gestureStarted = true;
            }
            else if (mmbDown || (handToolActive && lmbDown && !altHeld))
            {
                _navMode = NavigationMode.Pan;
                gestureStarted = true;
            }
        }

        // Scroll wheel zooms when not flying (in FlyLook, scroll adjusts fly speed below).
        if (isHovered && scroll != 0f && _navMode is NavigationMode.None or NavigationMode.Orbit or NavigationMode.Pan)
        {
            Float2 localMouse = mousePos - panelOrigin;
            DollyByScroll(scroll, localMouse, panelSize);
            consumed = true;
        }

        if (finishingFly)
        {
            if (tail.X != 0f || tail.Y != 0f)
            {
                _yaw += tail.X * 0.2f;
                _pitch = Math.Clamp(_pitch + tail.Y * 0.2f, -89f, 89f);
                _orbitPivot = _position + GetForwardFromAngles() * _orbitDistance;
                UpdateTransform();
                consumed = true;
            }
        }

        switch (_navMode)
        {
            case NavigationMode.Orbit:
            {
                // Drop stale pre-click MouseDelta on the button-down frame.
                Float2 delta = gestureStarted ? Float2.Zero : Input.MouseDelta;
                if (delta.X != 0f || delta.Y != 0f)
                {
                    _yaw += delta.X * 0.3f;
                    _pitch = Math.Clamp(_pitch + delta.Y * 0.3f, -89f, 89f);
                    _position = _orbitPivot - GetForwardFromAngles() * MathF.Max(_orbitDistance, MinOrbitDistance);
                    UpdateTransform();
                }
                consumed = true;
                break;
            }

            case NavigationMode.Pan:
            {
                Float2 delta = gestureStarted ? Float2.Zero : Input.MouseDelta * GetWindowToPaperScale();
                if (delta.X != 0f || delta.Y != 0f)
                {
                    float panScale = ComputePanWorldPerPixel(panelSize.Y);
                    Float3 right = _cameraObject.Transform.Right;
                    Float3 up = _cameraObject.Transform.Up;
                    Float3 shift = -right * (delta.X * panScale) + up * (delta.Y * panScale);
                    _position += shift;
                    _orbitPivot += shift;
                    UpdateTransform();
                }
                consumed = true;
                break;
            }

            case NavigationMode.DollyZoom:
            {
                Float2 rawDelta = _lookLocked ? _sceneLook.Read(Input.MouseDelta) : Input.MouseDelta;
                Float2 delta = gestureStarted ? Float2.Zero : rawDelta;
                float combined = delta.X + delta.Y;
                if (combined != 0f)
                {
                    if (IsOrthographic)
                    {
                        DollyByScroll(combined * 0.05f);
                    }
                    else
                    {
                        float zoomDelta = combined * 0.02f * MathF.Max(_orbitDistance, MinOrbitDistance);
                        ApplyDollyZoom(zoomDelta);
                    }
                }
                consumed = true;
                break;
            }

            case NavigationMode.FlyLook:
            {
                Float2 rawDelta = _lookLocked ? _sceneLook.Read(Input.MouseDelta) : Input.MouseDelta;
                Float2 delta = gestureStarted ? Float2.Zero : rawDelta;
                if (delta.X != 0f || delta.Y != 0f)
                {
                    _yaw += delta.X * 0.2f;
                    _pitch = Math.Clamp(_pitch + delta.Y * 0.2f, -89f, 89f);
                    // Update transform BEFORE reading Forward/Right for same-frame WASD!
                    UpdateTransform();
                    _orbitPivot = _position + _cameraObject.Transform.Forward * _orbitDistance;
                }

                Float3 forward = _cameraObject.Transform.Forward;
                Float3 right = _cameraObject.Transform.Right;
                Float3 move = Float3.Zero;

                if (Input.GetKey(KeyCode.W)) move += forward;
                if (Input.GetKey(KeyCode.S)) move -= forward;
                if (Input.GetKey(KeyCode.D)) move += right;
                if (Input.GetKey(KeyCode.A)) move -= right;
                if (Input.GetKey(KeyCode.E)) move += Float3.UnitY;
                if (Input.GetKey(KeyCode.Q)) move -= Float3.UnitY;

                float speed = _moveSpeed * navDt;
                if (Input.IsShiftPressed) speed *= 3f;

                if (Float3.LengthSquared(move) > 0f)
                {
                    move = Float3.Normalize(move) * speed;
                    _position += move;
                    _orbitPivot = _position + forward * _orbitDistance;
                    UpdateTransform();
                }

                // Scroll adjusts fly speed while RMB is held.
                if (scroll != 0f)
                {
                    _moveSpeed *= 1f + scroll * 0.15f;
                    _moveSpeed = MathF.Max(0.5f, MathF.Min(100f, _moveSpeed));
                    _speedChangedTime = Runtime.Time.UnscaledTotalTime;
                }

                consumed = true;
                break;
            }

            case NavigationMode.WaitRmbRelease:
                consumed = true;
                break;
        }

        // Unity alignment: Arrow keys move the SceneView camera when hovered and not typing/in a popup.
        if (allowFocusShortcut && isHovered && _navMode == NavigationMode.None && !Input.IsCtrlPressed && !altHeld)
        {
            Float3 arrowMove = Float3.Zero;
            Float3 forward = _cameraObject.Transform.Forward;
            Float3 right = _cameraObject.Transform.Right;
            if (Input.GetKey(KeyCode.Up)) arrowMove += forward;
            if (Input.GetKey(KeyCode.Down)) arrowMove -= forward;
            if (Input.GetKey(KeyCode.Right)) arrowMove += right;
            if (Input.GetKey(KeyCode.Left)) arrowMove -= right;

            if (Float3.LengthSquared(arrowMove) > 0f)
            {
                float speed = _moveSpeed * navDt * (Input.IsShiftPressed ? 3f : 1f);
                Float3 shift = Float3.Normalize(arrowMove) * speed;
                _position += shift;
                _orbitPivot += shift;
                UpdateTransform();
                consumed = true;
            }
        }

        // F = focus on selection
        if (allowFocusShortcut && isHovered && _navMode == NavigationMode.None && ShortcutManager.IsPressed("Scene/Focus"))
        {
            FocusSelection();
            consumed = true;
        }

        return consumed;
    }

    private bool Process2DInput(float dt, bool isHovered, Float2 mousePos, Float2 panelOrigin, Float2 panelSize,
        bool handToolActive, bool allowFocusShortcut)
    {
        ReleaseLookLock();

        bool windowFocused = Window.InternalWindow == null || Window.IsFocused;
        if (!windowFocused)
        {
            _navMode = NavigationMode.None;
            return false;
        }

        float navDt = MathF.Min(MathF.Max(dt, 0f), MaxNavigationDeltaSeconds);
        bool altHeld = Input.IsAltPressed;
        bool lmbHeld = Input.GetMouseButton(0);
        bool rmbHeld = Input.GetMouseButton(1);
        bool mmbHeld = Input.GetMouseButton(2);
        bool lmbDown = Input.GetMouseButtonDown(0);
        bool rmbDown = Input.GetMouseButtonDown(1);
        bool mmbDown = Input.GetMouseButtonDown(2);
        bool panHeld = rmbHeld || mmbHeld || (handToolActive && lmbHeld && !altHeld);
        bool panDown = rmbDown || mmbDown || (handToolActive && lmbDown && !altHeld);

        // Terminate active 2D gestures cleanly.
        if (_navMode == NavigationMode.DollyZoom)
        {
            if (!rmbHeld) _navMode = NavigationMode.None;
            else if (!altHeld) _navMode = NavigationMode.WaitRmbRelease;
        }
        else if (_navMode == NavigationMode.WaitRmbRelease)
        {
            if (!rmbHeld) _navMode = NavigationMode.None;
        }
        else if (_navMode == NavigationMode.Pan)
        {
            if (!panHeld) _navMode = NavigationMode.None;
        }
        else if (_navMode != NavigationMode.None)
        {
            _navMode = NavigationMode.None;
        }

        bool gestureStarted = false;
        if (_navMode == NavigationMode.None && isHovered)
        {
            if (altHeld && (rmbDown || (rmbHeld && Window.InternalWindow == null)))
            {
                _navMode = NavigationMode.DollyZoom;
                gestureStarted = rmbDown;
            }
            else if (panDown || (panHeld && !altHeld && Window.InternalWindow == null))
            {
                _navMode = NavigationMode.Pan;
                gestureStarted = panDown;
            }
        }

        if (!isHovered && _navMode == NavigationMode.None)
            return false;

        bool consumed = false;
        float scroll = Input.MouseWheelDelta;
        if (isHovered && scroll != 0f)
        {
            DollyByScroll(scroll, mousePos - panelOrigin, panelSize);
            consumed = true;
        }

        // Alt + RMB drag zooms ortho size in 2D mode (same drag sign as 3D: right/down = zoom in).
        if (_navMode == NavigationMode.DollyZoom)
        {
            Float2 delta = gestureStarted ? Float2.Zero : Input.MouseDelta;
            float zoomInput = (delta.X + delta.Y) * 0.05f;
            if (zoomInput != 0f)
                DollyByScroll(zoomInput);
            consumed = true;
        }
        // MMB, RMB, or Hand tool + LMB drag pans in exact screen-to-world XY units.
        else if (_navMode == NavigationMode.Pan)
        {
            Float2 delta = gestureStarted ? Float2.Zero : Input.MouseDelta * GetWindowToPaperScale();
            if (delta.X != 0f || delta.Y != 0f)
            {
                float worldPerPixel = ComputePanWorldPerPixel(panelSize.Y);
                Float3 right = _cameraObject.Transform.Right;
                Float3 up = _cameraObject.Transform.Up;
                Float3 shift = -right * (delta.X * worldPerPixel) + up * (delta.Y * worldPerPixel);
                _position += shift;
                _orbitPivot += shift;
                UpdateTransform();
            }
            consumed = true;
        }
        else if (_navMode == NavigationMode.WaitRmbRelease)
        {
            consumed = true;
        }

        // Arrow keys pan in 2D mode.
        if (allowFocusShortcut && isHovered && _navMode == NavigationMode.None && !Input.IsCtrlPressed && !altHeld)
        {
            Float3 move2D = Float3.Zero;
            if (Input.GetKey(KeyCode.Right)) move2D += _cameraObject.Transform.Right;
            if (Input.GetKey(KeyCode.Left)) move2D -= _cameraObject.Transform.Right;
            if (Input.GetKey(KeyCode.Up)) move2D += _cameraObject.Transform.Up;
            if (Input.GetKey(KeyCode.Down)) move2D -= _cameraObject.Transform.Up;
            if (Float3.LengthSquared(move2D) > 0f)
            {
                float speed = MathF.Max(1f, _camera.OrthographicSize * 0.5f) * navDt * (Input.IsShiftPressed ? 3f : 1f);
                Float3 shift = Float3.Normalize(move2D) * speed;
                _position += shift;
                _orbitPivot += shift;
                UpdateTransform();
                consumed = true;
            }
        }

        // F = focus on selection while staying aligned to XY.
        if (allowFocusShortcut && isHovered && _navMode == NavigationMode.None && ShortcutManager.IsPressed("Scene/Focus"))
        {
            FocusSelection();
            consumed = true;
        }

        return consumed;
    }

    private static float GetWindowToPaperScale()
    {
        var win = Window.InternalWindow;
        if (win == null) return 1f;
        var winSize = win.Size;
        if (winSize.X <= 0) return 1f;
        var fb = win.FramebufferSize;
        float cs = Math.Max(0.01f, Window.ContentScale);
        float us = Math.Max(0.01f, EditorTheme.UserScale);
        float csFbWin = (float)fb.X / winSize.X;
        return csFbWin / (cs * us);
    }

    /// <summary>World units moved per logical screen pixel during pan (exact for ortho, distance-scaled for persp).</summary>
    internal float ComputePanWorldPerPixel(float panelHeight)
    {
        float h = MathF.Max(1f, panelHeight);
        if (IsOrthographic)
            return _camera.OrthographicSize / h;
        float fovRad = _camera.FieldOfView * MathF.PI / 180f;
        float worldHeight = 2f * MathF.Max(_orbitDistance, MinOrbitDistance) * MathF.Tan(fovRad * 0.5f);
        return worldHeight / h;
    }

    /// <summary>Clamped dolly zoom along camera forward so the camera never creeps past <see cref="MinOrbitDistance"/>.</summary>
    internal void ApplyDollyZoom(float zoomDelta)
    {
        if (zoomDelta == 0f || !float.IsFinite(zoomDelta)) return;
        float nextDist = Math.Clamp(_orbitDistance - zoomDelta, MinOrbitDistance, MaxOrbitDistance);
        float actualDolly = _orbitDistance - nextDist;
        if (actualDolly == 0f) return;
        _orbitDistance = nextDist;
        _position = _orbitPivot - GetForwardFromAngles() * _orbitDistance;
        SyncClipPlanes();
        UpdateTransform();
    }

    private void BeginLookLock(bool zooming)
    {
        Input.PushLockContext(_lockContext);
        Input.LockCursor();
        _lookLocked = true;
        _sceneLook.Begin(zooming);
    }

    /// <summary>Show the cursor and pop the scene-view lock context if this camera holds it.</summary>
    internal void ReleaseLookLock()
    {
        if (!_lookLocked) return;
        _lookLocked = false;
        _sceneLook.End();
        Input.UnlockCursor();
        Input.PopLockContext();
    }

    /// <summary>
    /// Wheel zoom. Perspective dollies along the view forward (clamped to never pierce pivot);
    /// orthographic/2D scales the ortho size, anchoring under <paramref name="mouseLocal"/> when supplied
    /// while preserving the canonical <c>_position = _orbitPivot - Forward * _orbitDistance</c> invariant.
    /// </summary>
    internal void DollyByScroll(float scroll, Float2? mouseLocal = null, Float2? panelSize = null)
    {
        if (scroll == 0f || !float.IsFinite(scroll)) return;

        if (IsOrthographic)
        {
            float oldSize = _camera.OrthographicSize;
            float factor = MathF.Max(0.05f, 1f - scroll * 0.1f);
            float newSize = Math.Clamp(oldSize * factor, MinOrbitDistance, MaxOrbitDistance);
            float actualRatio = oldSize > 1e-6f ? newSize / oldSize : factor;
            _orbitDistance = Math.Clamp(_orbitDistance * actualRatio, MinOrbitDistance, MaxOrbitDistance);
            _camera.OrthographicSize = newSize;

            if (mouseLocal is { } local && panelSize is { X: > 1f, Y: > 1f } size)
            {
                // Anchor the world point under the cursor so zoom-to-cursor matches Unity 2D/Iso.
                float offsetX = local.X - size.X * 0.5f;
                float offsetY = size.Y * 0.5f - local.Y;
                float deltaScale = (oldSize - newSize) / size.Y;
                Float3 cursorShift = _cameraObject.Transform.Right * (offsetX * deltaScale)
                    + _cameraObject.Transform.Up * (offsetY * deltaScale);
                _orbitPivot += cursorShift;
            }

            _position = _orbitPivot - GetForwardFromAngles() * _orbitDistance;
            SyncClipPlanes();
            UpdateTransform();
            return;
        }

        ApplyDollyZoom(scroll * _orbitDistance * 0.1f);
    }

    public void FocusSelection()
    {
        // Overlay UI is laid out in world space only while this override is on (the Scene view
        // render path also sets it). Push the Scene RT size too so ConstantPixelSize canvases
        // match the Scene view layout rather than falling back to the host window size.
        bool prevWorldSpace = GameCanvas.EditorWorldSpaceOverride;
        Float2? prevScreenOverride = GameCanvas.ScreenSizeOverride;
        GameCanvas.EditorWorldSpaceOverride = true;
        if (_renderTarget != null && _renderTarget.Width > 0 && _renderTarget.Height > 0)
            GameCanvas.ScreenSizeOverride = new Float2(_renderTarget.Width, _renderTarget.Height);
        try
        {
            FocusSelectionCore();
        }
        finally
        {
            GameCanvas.ScreenSizeOverride = prevScreenOverride;
            GameCanvas.EditorWorldSpaceOverride = prevWorldSpace;
        }
    }

    private void FocusSelectionCore()
    {
        Float3 min = new(float.MaxValue);
        Float3 max = new(float.MinValue);
        bool anyBounds = false;
        int goCount = 0;
        bool allUi = true;
        GameCanvas? primaryUiCanvas = null;
        Float3 positionSum = Float3.Zero;

        foreach (var go in Selection.GetSelected<GameObject>())
        {
            goCount++;
            positionSum += go.Transform.Position;
            AccumulateRendererBounds(go, ref min, ref max, ref anyBounds);

            GameCanvas? canvas = go.GetComponent<GameCanvas>() ?? go.GetComponentInParent<GameCanvas>(includeSelf: true);
            if (canvas != null && (go.RectTransform != null || ReferenceEquals(go, canvas.GameObject)))
                primaryUiCanvas ??= canvas;
            else
                allUi = false;
        }
        if (goCount == 0) return;

        if (!anyBounds)
        {
            foreach (var go in Selection.GetSelected<GameObject>())
                AccumulateColliderBounds(go, ref min, ref max, ref anyBounds);
        }

        // Frame size is driven by renderer bounds when any are present; otherwise fall
        // back to the Transform position(s) so even empty GOs (lights, cameras) focus.
        Float3 target;
        float radius;
        if (anyBounds)
        {
            target = (min + max) * 0.5f;
            Float3 size = max - min;
            radius = MathF.Max(0.5f, Float3.Length(size) * 0.5f);
        }
        else
        {
            target = positionSum / goCount;
            radius = 0.5f;
        }

        // When double-clicking/framing UI in 3D mode while viewing edge-on or from behind the
        // canvas plane, turn the camera to face the canvas front so the UI is immediately visible.
        if (allUi && primaryUiCanvas != null && !_is2DMode)
        {
            Float4x4 c2w = primaryUiCanvas.CanvasToWorld;
            Float3 originW = Float4x4.TransformPoint(Float3.Zero, c2w);
            Float3 rightW = Float4x4.TransformPoint(Float3.UnitX, c2w) - originW;
            Float3 upW = Float4x4.TransformPoint(Float3.UnitY, c2w) - originW;
            Float3 canvasNormal = Float3.Cross(rightW, upW);
            float nLenSq = Float3.LengthSquared(canvasNormal);
            if (nLenSq > 1e-10f)
            {
                Float3 uiForward = canvasNormal / MathF.Sqrt(nLenSq);
                if (Float3.Dot(GetForwardFromAngles(), uiForward) < 0.25f)
                {
                    _yaw = MathF.Atan2(uiForward.X, uiForward.Z) * (180f / MathF.PI);
                    _pitch = Math.Clamp(MathF.Asin(Math.Clamp(-uiForward.Y, -1f, 1f)) * (180f / MathF.PI), -89f, 89f);
                }
            }
        }

        // Distance that fits the object in the vertical FOV, with a little padding.
        float fovRad = _camera.FieldOfView * MathF.PI / 180f;
        float dist = radius / MathF.Tan(fovRad * 0.5f) + radius;
        dist = MathF.Max(dist, 0.5f);

        // Set orbit distance and position camera to look at target
        _orbitDistance = dist;
        _orbitPivot = target;
        _position = target - GetForwardFromAngles() * dist;
        SyncClipPlanes();
        UpdateTransform();

        // An orthographic camera doesn't zoom by moving, so framing must also size the ortho
        // volume: fit the selection's extents (projected onto the view axes) into the vertical
        // extent, accounting for the viewport aspect, with comfortable padding for Rect handles.
        if (IsOrthographic)
        {
            Float3 halfExtents = anyBounds ? (max - min) * 0.5f : new Float3(radius);
            Float3 viewRight = _cameraObject.Transform.Right;
            Float3 viewUp = _cameraObject.Transform.Up;
            float radiusX = MathF.Abs(halfExtents.X * viewRight.X)
                          + MathF.Abs(halfExtents.Y * viewRight.Y)
                          + MathF.Abs(halfExtents.Z * viewRight.Z);
            float radiusY = MathF.Abs(halfExtents.X * viewUp.X)
                          + MathF.Abs(halfExtents.Y * viewUp.Y)
                          + MathF.Abs(halfExtents.Z * viewUp.Z);

            float aspect = _renderTarget != null && _renderTarget.Height > 0
                ? _renderTarget.Width / (float)_renderTarget.Height
                : 16f / 9f;

            // OrthographicSize is the FULL vertical extent (see Camera.GetProjectionMatrix:
            // CreateOrtho(size * aspect, size)), so fit twice the vertical half-extent.
            float halfVertical = MathF.Max(radiusY, radiusX / MathF.Max(aspect, 0.01f));
            _camera.OrthographicSize = MathF.Max(0.1f, 2f * halfVertical * (allUi ? 1.25f : 1.1f));
            SyncClipPlanes();
            _poseVersion++;
        }
    }

    /// <summary>True when the editor camera is locked in Unity-style 2D mode (ortho, XY plane, no orbit).</summary>
    public bool Is2DMode => _is2DMode;

    /// <summary>True when the editor camera is orthographic (2D mode or the view-cube Iso projection).</summary>
    public bool IsOrthographic => _camera.ProjectionMode == Camera.ProjectionType.Orthographic;

    /// <summary>
    /// Enters or exits 2D mode. Entering snapshots the 3D pose, switches to orthographic projection,
    /// and squares up down +Z onto the XY plane (even if Iso was already enabled). Exiting restores
    /// the saved 3D pose and respects <paramref name="viewOrthographic"/>.
    /// </summary>
    public void Set2DMode(bool is2D, bool viewOrthographic)
    {
        if (is2D == _is2DMode)
        {
            if (!is2D)
                SetProjectionOrthographic(viewOrthographic);
            else if (_camera.ProjectionMode != Camera.ProjectionType.Orthographic)
            {
                _camera.ProjectionMode = Camera.ProjectionType.Orthographic;
                SyncClipPlanes();
                _poseVersion++;
            }
            return;
        }

        if (is2D)
        {
            ReleaseLookLock();
            _navMode = NavigationMode.None;
            _saved3DPosition = _position;
            _saved3DYaw = _yaw;
            _saved3DPitch = _pitch;
            _saved3DOrbitDistance = _orbitDistance;
            _saved3DOrbitPivot = _orbitPivot;
            _hasSaved3DPose = true;
            _is2DMode = true;

            Float3 pivot = _position + GetForwardFromAngles() * _orbitDistance;
            if (_camera.ProjectionMode != Camera.ProjectionType.Orthographic)
            {
                float fovRad = _camera.FieldOfView * MathF.PI / 180f;
                _camera.OrthographicSize = MathF.Max(MinOrbitDistance, 2f * _orbitDistance * MathF.Tan(fovRad * 0.5f));
                _camera.ProjectionMode = Camera.ProjectionType.Orthographic;
            }

            _orbitPivot = pivot;
            _yaw = 0f;
            _pitch = 0f;
            _position = pivot - GetForwardFromAngles() * MathF.Max(_orbitDistance, MinOrbitDistance);
            SyncClipPlanes();
            UpdateTransform();
            return;
        }

        _is2DMode = false;
        if (_hasSaved3DPose)
        {
            _position = _saved3DPosition;
            _yaw = _saved3DYaw;
            _pitch = _saved3DPitch;
            _orbitDistance = _saved3DOrbitDistance;
            _orbitPivot = _saved3DOrbitPivot;
            _hasSaved3DPose = false;
        }

        _camera.ProjectionMode = viewOrthographic
            ? Camera.ProjectionType.Orthographic
            : Camera.ProjectionType.Perspective;
        SyncClipPlanes();
        UpdateTransform();
    }

    /// <summary>
    /// Switch projection without snapping the view. The view cube's Perspective/Iso toggle uses this;
    /// the toolbar 2D button still calls <see cref="SetOrthographic"/> so entering 2D also squares up.
    /// </summary>
    public void SetProjectionOrthographic(bool orthographic)
    {
        var mode = orthographic ? Camera.ProjectionType.Orthographic : Camera.ProjectionType.Perspective;
        if (_camera.ProjectionMode == mode) return;
        float fovRad = _camera.FieldOfView * MathF.PI / 180f;
        float halfTan = MathF.Max(1e-4f, MathF.Tan(fovRad * 0.5f));
        _camera.ProjectionMode = mode;
        if (orthographic)
        {
            _camera.OrthographicSize = MathF.Max(0.1f, 2f * _orbitDistance * halfTan);
        }
        else
        {
            _orbitDistance = Math.Clamp(_camera.OrthographicSize / (2f * halfTan), MinOrbitDistance, MaxOrbitDistance);
            _position = _orbitPivot - GetForwardFromAngles() * _orbitDistance;
        }
        SyncClipPlanes();
        UpdateTransform();
    }

    /// <summary>
    /// Point the camera along <paramref name="forward"/> while keeping the current orbit pivot, like
    /// clicking an axis on Unity's scene gizmo (Right/Top/Front/...).
    /// </summary>
    public void LookAlong(Float3 forward)
    {
        Float3 dir = Float3.Normalize(forward);
        if (Float3.LengthSquared(dir) < 1e-8f) return;

        Float3 pivot = _position + GetForwardFromAngles() * _orbitDistance;
        float yaw = MathF.Atan2(dir.X, dir.Z) * (180f / MathF.PI);
        float pitch = MathF.Asin(Math.Clamp(-dir.Y, -1f, 1f)) * (180f / MathF.PI);
        _yaw = yaw;
        _pitch = Math.Clamp(pitch, -89f, 89f);
        _orbitPivot = pivot;
        _position = pivot - GetForwardFromAngles() * MathF.Max(_orbitDistance, MinOrbitDistance);
        UpdateTransform();
    }

    private static void AccumulateRendererBounds(GameObject go, ref Float3 min, ref Float3 max, ref bool any)
    {
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null && mr.Mesh.Res != null)
        {
            var wb = mr.Mesh.Res.bounds.TransformBy(go.Transform.LocalToWorldMatrix);
            min = new Float3(MathF.Min(min.X, wb.Min.X), MathF.Min(min.Y, wb.Min.Y), MathF.Min(min.Z, wb.Min.Z));
            max = new Float3(MathF.Max(max.X, wb.Max.X), MathF.Max(max.Y, wb.Max.Y), MathF.Max(max.Z, wb.Max.Z));
            any = true;
        }
        var smr = go.GetComponent<SkinnedMeshRenderer>();
        if (smr != null && smr.SharedMesh.Res != null)
        {
            var wb = smr.SharedMesh.Res.bounds.TransformBy(go.Transform.LocalToWorldMatrix);
            min = new Float3(MathF.Min(min.X, wb.Min.X), MathF.Min(min.Y, wb.Min.Y), MathF.Min(min.Z, wb.Min.Z));
            max = new Float3(MathF.Max(max.X, wb.Max.X), MathF.Max(max.Y, wb.Max.Y), MathF.Max(max.Z, wb.Max.Z));
            any = true;
        }

        if (go.GetComponent<SpriteRenderer>() is { } renderer && renderer.Sprite.Res != null)
        {
            var bounds = renderer.WorldBounds;
            Encapsulate(ref min, ref max, bounds.Min, bounds.Max);
            any = true;
        }

        // UI lives on RectTransforms, not MeshRenderers. Overlay canvases are shown in world space
        // in the Scene view, so framing has to use that same mapping or F / Hierarchy double-click
        // would orbit a 0.5-unit point at the transform origin while the canvas is 13 units across.
        if (go.GetComponent<GameCanvas>() is { } canvas
            && canvas.TryGetWorldAabb(out Float3 canvasMin, out Float3 canvasMax))
        {
            Encapsulate(ref min, ref max, canvasMin, canvasMax);
            any = true;
        }
        else if (go.GetComponent<UIBehaviour>() is { } ui
            && ui.GetCanvas() is { } owner
            && owner.TryGetWorldAabb(ui, out Float3 uiMin, out Float3 uiMax))
        {
            Encapsulate(ref min, ref max, uiMin, uiMax);
            any = true;
        }
        else if (go.RectTransform is { } rectOnly
            && go.GetComponentInParent<GameCanvas>() is { } rectCanvas
            && rectCanvas.TryGetWorldAabb(rectOnly, out Float3 rectMin, out Float3 rectMax))
        {
            // Grouping nodes carry only a RectTransform (no UIBehaviour); map their layout rect
            // through the owning canvas exactly like rendered elements so framing fits them too.
            Encapsulate(ref min, ref max, rectMin, rectMax);
            any = true;
        }

        foreach (var child in go.Children)
        {
            if (!child.Enabled) continue;
            AccumulateRendererBounds(child, ref min, ref max, ref any);
        }
    }

    private static void AccumulateColliderBounds(GameObject go, ref Float3 min, ref Float3 max, ref bool any)
    {
        var collider = go.GetComponent<Collider>();
        if (collider != null)
        {
            Float3 localHalf;
            switch (collider)
            {
                case BoxCollider box:
                    localHalf = box.Size * 0.5f;
                    break;
                case SphereCollider sphere:
                    localHalf = new Float3(sphere.Radius);
                    break;
                case CapsuleCollider capsule:
                    localHalf = new Float3(capsule.Radius, MathF.Max(capsule.Height * 0.5f, capsule.Radius), capsule.Radius);
                    break;
                case CylinderCollider cyl:
                    localHalf = new Float3(cyl.Radius, cyl.Height * 0.5f, cyl.Radius);
                    break;
                case ConeCollider cone:
                    localHalf = new Float3(cone.Radius, cone.Height * 0.5f, cone.Radius);
                    break;
                case MeshCollider mc when mc.Mesh.Res != null:
                {
                    var wbMesh = mc.Mesh.Res.bounds.TransformBy(go.Transform.LocalToWorldMatrix);
                    Encapsulate(ref min, ref max, wbMesh.Min, wbMesh.Max);
                    any = true;
                    goto Children;
                }
                default:
                    goto Children;
            }
            var localBox = new AABB(collider.Center - localHalf, collider.Center + localHalf);
            var wb = localBox.TransformBy(go.Transform.LocalToWorldMatrix);
            Encapsulate(ref min, ref max, wb.Min, wb.Max);
            any = true;
        }
        else if (go.GetComponent<CharacterController>() is { } cc)
        {
            float halfH = MathF.Max(cc.Height * 0.5f, cc.Radius);
            Float3 center = go.Transform.Position + new Float3(0f, halfH, 0f);
            Float3 ext = new(cc.Radius, halfH, cc.Radius);
            Encapsulate(ref min, ref max, center - ext, center + ext);
            any = true;
        }

    Children:
        foreach (var child in go.Children)
        {
            if (!child.Enabled) continue;
            AccumulateColliderBounds(child, ref min, ref max, ref any);
        }
    }

    private static void Encapsulate(ref Float3 min, ref Float3 max, Float3 a, Float3 b)
    {
        min = new Float3(MathF.Min(min.X, a.X), MathF.Min(min.Y, a.Y), MathF.Min(min.Z, a.Z));
        max = new Float3(MathF.Max(max.X, b.X), MathF.Max(max.Y, b.Y), MathF.Max(max.Z, b.Z));
        min = new Float3(MathF.Min(min.X, b.X), MathF.Min(min.Y, b.Y), MathF.Min(min.Z, b.Z));
        max = new Float3(MathF.Max(max.X, a.X), MathF.Max(max.Y, a.Y), MathF.Max(max.Z, a.Z));
    }

    /// <summary>
    /// Switch between the perspective fly camera and the axis-aligned orthographic view used for 2D
    /// work. Entering 2D squares up the view down +Z and keeps the framed extent roughly the same as
    /// the perspective view had, so the toggle doesn't jump the user somewhere unexpected.
    /// </summary>
    public void SetOrthographic(bool orthographic)
    {
        var mode = orthographic ? Camera.ProjectionType.Orthographic : Camera.ProjectionType.Perspective;
        if (_camera.ProjectionMode == mode) return;

        _camera.ProjectionMode = mode;
        if (!orthographic)
        {
            SyncClipPlanes();
            _poseVersion++;
            return;
        }

        // Match the vertical extent the perspective view covered at the current orbit distance.
        float fovRad = _camera.FieldOfView * MathF.PI / 180f;
        _camera.OrthographicSize = MathF.Max(0.1f, 2f * _orbitDistance * MathF.Tan(fovRad * 0.5f));
        SyncClipPlanes();
        SetOrientation(0f, 0f);
    }

    /// <summary>
    /// Orthographic iso/2D must see the ground that sits toward the camera (screen-bottom).
    /// A positive near plane clips that slab and leaves a clear-color band; a symmetric
    /// clip volume around the camera matches how an editor ortho frustum is supposed to work.
    /// </summary>
    internal void SyncClipPlanes()
    {
        if (_camera.ProjectionMode == Camera.ProjectionType.Orthographic)
        {
            float extent = MathF.Max(_camera.OrthographicSize, _orbitDistance);
            extent = Math.Clamp(MathF.Max(extent * 8f, 50f), 50f, MaxClipExtent);
            _camera.NearClipPlane = -extent;
            _camera.FarClipPlane = extent;
            return;
        }

        // Dynamic perspective near plane (Unity SceneView parity): scales with orbit distance so
        // 24-bit forward-Z depth retains millimeter precision across 500–2000m scenes instead of
        // collapsing to multi-centimeter Z-fighting at fixed near = 0.1m.
        float near = Math.Clamp(_orbitDistance * 0.005f, 0.05f, 2.0f);
        float far = Math.Clamp(MathF.Max(near * 2000f, _orbitDistance * 100f), 1000f, MaxClipExtent);
        _camera.NearClipPlane = near;
        _camera.FarClipPlane = far;
    }

    public void SetOrientation(float yaw, float pitch)
    {
        _yaw = yaw;
        _pitch = NormalizePitch(pitch);
        _orbitPivot = _position + GetForwardFromAngles() * _orbitDistance;
        UpdateTransform();
    }

    public Ray ScreenPointToRay(Float2 screenPos, Float2 panelSize)
    {
        return _camera.ScreenPointToRay(screenPos, panelSize);
    }

    /// <summary>Compute forward direction from yaw/pitch angles without reading the transform.</summary>
    private Float3 GetForwardFromAngles()
    {
        float yawRad = _yaw * MathF.PI / 180f;
        float pitchRad = _pitch * MathF.PI / 180f;
        float cosPitch = MathF.Cos(pitchRad);
        return new Float3(
            MathF.Sin(yawRad) * cosPitch,
            -MathF.Sin(pitchRad),
            MathF.Cos(yawRad) * cosPitch
        );
    }

    private void UpdateTransform()
    {
        _cameraObject.Transform.Position = _position;
        _cameraObject.Transform.LocalEulerAngles = new Float3(_pitch, _yaw, 0);
        _poseVersion++;
    }

    public void Dispose()
    {
        ReleaseLookLock();
        ReleaseSceneReferences();
        // This camera renders while detached from a Scene, so GameObject's
        // HasBeenEnabled gate does not own its component/resource cleanup.
        _camera.Dispose();
        _cameraObject.Dispose();
        // A tab can close during Paper input, after layout queued this frame's
        // viewport draw. Retire the target after painting, just as on resize.
        if (_renderTarget != null)
            Graphics.DeferDispose(_renderTarget);
        _renderTarget = null;
        _pendingTargetWidth = 0;
        _pendingTargetHeight = 0;
    }
}
