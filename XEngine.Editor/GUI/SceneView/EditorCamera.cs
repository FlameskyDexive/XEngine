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

    // Orbit distance and the pivot captured at the start of an orbit gesture.
    internal const float MinOrbitDistance = 0.1f;
    internal const float MaxOrbitDistance = 100_000f;
    internal const float MaxClipExtent = 1_000_000f;
    private float _orbitDistance = 10f;
    private Float3 _orbitPivot;
    private bool _wasOrbiting;
    private bool _isOrbiting;
    private bool _isPanning;
    private bool _wasAltRmb;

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

    /// <summary>Set the camera position directly.</summary>
    public void SetPosition(Float3 position)
    {
        _position = position;
        UpdateTransform();
    }

    /// <summary>Restore full navigation state (position + yaw/pitch). Pitch is clamped.</summary>
    public void SetPose(Float3 position, float yaw, float pitch)
    {
        _position = position;
        _yaw = yaw;
        _pitch = MathF.Max(-89f, MathF.Min(89f, pitch));
        UpdateTransform();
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
            return Process2DInput(isHovered, mousePos, panelOrigin, panelSize, handToolActive, allowFocusShortcut);

        if (_lookLocked && !Window.IsFocused)
            ReleaseLookLock();
        if (!Window.IsFocused)
        {
            _isOrbiting = false;
            _wasOrbiting = false;
            _isPanning = false;
            _wasAltRmb = false;
        }

        bool rmbHeld = Input.GetMouseButton(1);
        if (_lookLocked && !Input.CursorLocked)
        {
            _sceneLook.End();
            _lookLocked = false;
        }
        bool finishing = _lookLocked && !rmbHeld;
        Float2 tail = finishing ? _sceneLook.Finish() : Float2.Zero;
        if (finishing) ReleaseLookLock();

        bool altHeld = Input.IsAltPressed;
        bool lmbHeld = Input.GetMouseButton(0);
        bool mmbHeld = Input.GetMouseButton(2);
        bool lmbDown = Input.GetMouseButtonDown(0);
        bool mmbDown = Input.GetMouseButtonDown(2);

        if (_isOrbiting && (!altHeld || !lmbHeld))
            _isOrbiting = false;
        if (_isPanning && !mmbHeld && !(handToolActive && lmbHeld && !altHeld))
            _isPanning = false;

        bool looking = _lookLocked || rmbHeld || tail.X != 0 || tail.Y != 0;
        if (!isHovered && !looking && !_isOrbiting && !_isPanning)
        {
            _wasOrbiting = false;
            _wasAltRmb = false;
            return false;
        }

        _lockContext.PanelOrigin = panelOrigin;
        _lockContext.PanelSize = panelSize;

        bool consumed = false;
        float scroll = Input.MouseWheelDelta;

        bool beginLook = isHovered && rmbHeld && Input.GetMouseButtonDown(1) && !_lookLocked && !Input.CursorLocked;
        if (beginLook) BeginLookLock();
        Float2 lookDelta = tail;
        if (_lookLocked)
            lookDelta = beginLook ? Input.MouseDelta : _sceneLook.Read(Input.MouseDelta);

        // Scroll to dolly forward/back (also adjusts orbit distance). Orthographic views
        // must change OrthographicSize — moving along forward does not zoom an ortho camera.
        if (isHovered && scroll != 0 && !rmbHeld)
        {
            Float2 localMouse = mousePos - panelOrigin;
            DollyByScroll(scroll, localMouse, panelSize);
            consumed = true;
        }

        // Alt + Left mouse = orbit around a pivot captured when the gesture starts.
        // Latched on button-down inside the viewport so dragging outside the edge continues smoothly.
        if (!_isOrbiting && isHovered && altHeld && lmbDown && !rmbHeld && !mmbHeld)
        {
            _isOrbiting = true;
            _orbitPivot = ComputeOrbitPivot();
            _orbitDistance = MathF.Max(MinOrbitDistance, Float3.Length(_orbitPivot - _position));
        }
        if (_isOrbiting)
        {
            Float2 delta = Input.MouseDelta;
            if (delta.X != 0f || delta.Y != 0f)
            {
                _yaw += delta.X * 0.3f;
                _pitch += delta.Y * 0.3f;
                _pitch = MathF.Max(-89f, MathF.Min(89f, _pitch));

                // Reposition so the pivot stays fixed and centered, using the transform's actual forward.
                UpdateTransform();
                _position = _orbitPivot - _cameraObject.Transform.Forward * _orbitDistance;
                UpdateTransform();
            }
            consumed = true;
        }
        _wasOrbiting = _isOrbiting;

        // Alt + Right mouse = dolly zoom (mutually exclusive with RMB look rotation!).
        bool altRmb = altHeld && rmbHeld && _lookLocked;
        if (altRmb)
        {
            float zoomDelta = (lookDelta.X + lookDelta.Y) * 0.02f * MathF.Max(_orbitDistance, MinOrbitDistance);
            ApplyDollyZoom(zoomDelta);
            _wasAltRmb = true;
            consumed = true;
        }

        // Middle mouse (or Hand tool + LMB) = pan, latched across viewport edge.
        if (!_isPanning && isHovered && !_isOrbiting && (mmbDown || (handToolActive && lmbDown && !altHeld)))
            _isPanning = true;
        if (_isPanning && !_isOrbiting)
        {
            Float2 delta = Input.MouseDelta;
            if (delta.X != 0f || delta.Y != 0f)
            {
                float panScale = ComputePanWorldPerPixel(panelSize.Y);
                Float3 right = _cameraObject.Transform.Right;
                Float3 up = _cameraObject.Transform.Up;
                _position -= right * (delta.X * panScale);
                _position += up * (delta.Y * panScale);
                _orbitPivot = _position + _cameraObject.Transform.Forward * _orbitDistance;
                UpdateTransform();
            }
            consumed = true;
        }

        // Right mouse = look + WASD. Never rotate during or on the tail frame of Alt+RMB dolly zoom.
        bool suppressLookRotation = altRmb || (finishing && _wasAltRmb);
        if (!suppressLookRotation && (lookDelta.X != 0 || lookDelta.Y != 0))
        {
            _yaw += lookDelta.X * 0.2f;
            _pitch += lookDelta.Y * 0.2f;
            _pitch = MathF.Max(-89f, MathF.Min(89f, _pitch));
            if (finishing)
            {
                UpdateTransform();
                consumed = true;
            }
        }
        if (finishing)
            _wasAltRmb = false;

        if (rmbHeld && _lookLocked && !altRmb)
        {
            _wasAltRmb = false;
            // WASD movement
            Float3 forward = _cameraObject.Transform.Forward;
            Float3 right = _cameraObject.Transform.Right;
            Float3 move = Float3.Zero;

            if (Input.GetKey(KeyCode.W)) move += forward;
            if (Input.GetKey(KeyCode.S)) move -= forward;
            if (Input.GetKey(KeyCode.D)) move += right;
            if (Input.GetKey(KeyCode.A)) move -= right;
            if (Input.GetKey(KeyCode.E) || Input.GetKey(KeyCode.Space)) move += Float3.UnitY;
            if (Input.GetKey(KeyCode.Q)) move -= Float3.UnitY;

            float speed = _moveSpeed * dt;
            if (Input.IsShiftPressed) speed *= 3f;

            if (Float3.LengthSquared(move) > 0)
            {
                move = Float3.Normalize(move) * speed;
                _position += move;
                _orbitPivot = _position + forward * _orbitDistance;
            }

            // Scroll adjusts move speed while RMB held
            if (scroll != 0)
            {
                _moveSpeed *= 1f + scroll * 0.15f;
                _moveSpeed = MathF.Max(0.5f, MathF.Min(100f, _moveSpeed));
                _speedChangedTime = Runtime.Time.UnscaledTotalTime;
            }

            UpdateTransform();
            consumed = true;
        }

        // F = focus on selection
        if (allowFocusShortcut && isHovered && !rmbHeld && ShortcutManager.IsPressed("Scene/Focus"))
        {
            FocusSelection();
            consumed = true;
        }

        return consumed;
    }

    private bool Process2DInput(bool isHovered, Float2 mousePos, Float2 panelOrigin, Float2 panelSize,
        bool handToolActive, bool allowFocusShortcut)
    {
        ReleaseLookLock();
        _isOrbiting = false;
        _wasOrbiting = false;
        _wasAltRmb = false;

        bool panHeld = Input.GetMouseButton(1) || Input.GetMouseButton(2)
            || (handToolActive && Input.GetMouseButton(0) && !Input.IsAltPressed);
        if (_isPanning && !panHeld)
            _isPanning = false;
        if (!_isPanning && isHovered && panHeld)
            _isPanning = true;

        if (!isHovered && !_isPanning)
            return false;

        bool consumed = false;
        float scroll = Input.MouseWheelDelta;
        if (isHovered && scroll != 0f)
        {
            DollyByScroll(scroll, mousePos - panelOrigin, panelSize);
            consumed = true;
        }

        // Alt + RMB drag zooms ortho size in 2D mode without tilting out of the XY plane.
        bool altRmb = Input.IsAltPressed && Input.GetMouseButton(1);
        if (altRmb)
        {
            Float2 delta = Input.MouseDelta;
            float zoomInput = (delta.X - delta.Y) * 0.05f;
            if (zoomInput != 0f)
            {
                DollyByScroll(zoomInput);
                consumed = true;
            }
        }
        // MMB, RMB, or Hand tool + LMB drag pans in exact screen-to-world XY units (latched).
        else if (_isPanning)
        {
            Float2 delta = Input.MouseDelta;
            if (delta.X != 0f || delta.Y != 0f)
            {
                float worldPerPixel = ComputePanWorldPerPixel(panelSize.Y);
                Float3 right = _cameraObject.Transform.Right;
                Float3 up = _cameraObject.Transform.Up;
                _position -= right * (delta.X * worldPerPixel);
                _position += up * (delta.Y * worldPerPixel);
                _orbitPivot = _position + _cameraObject.Transform.Forward * _orbitDistance;
                UpdateTransform();
            }
            consumed = true;
        }

        // F = focus on selection while staying aligned to XY.
        if (allowFocusShortcut && isHovered && !panHeld && ShortcutManager.IsPressed("Scene/Focus"))
        {
            FocusSelection();
            consumed = true;
        }

        return consumed;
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
        _position += GetForwardFromAngles() * actualDolly;
        _orbitDistance = nextDist;
        _orbitPivot = _position + GetForwardFromAngles() * _orbitDistance;
        UpdateTransform();
    }

    private void BeginLookLock()
    {
        Input.PushLockContext(_lockContext);
        Input.LockCursor();
        _lookLocked = true;
        _sceneLook.Begin(Input.IsAltPressed);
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
    /// orthographic/2D scales the ortho size, anchoring under <paramref name="mouseLocal"/> when supplied.
    /// </summary>
    internal void DollyByScroll(float scroll, Float2? mouseLocal = null, Float2? panelSize = null)
    {
        if (scroll == 0f) return;

        if (IsOrthographic)
        {
            float oldSize = _camera.OrthographicSize;
            float factor = MathF.Max(0.05f, 1f - scroll * 0.1f);
            float newSize = Math.Clamp(oldSize * factor, MinOrbitDistance, MaxOrbitDistance);
            _orbitDistance = Math.Clamp(_orbitDistance * factor, MinOrbitDistance, MaxOrbitDistance);
            _camera.OrthographicSize = newSize;

            if (mouseLocal is { } local && panelSize is { X: > 1f, Y: > 1f } size)
            {
                // Anchor the world point under the cursor so zoom-to-cursor matches Unity 2D/Iso.
                float offsetX = local.X - size.X * 0.5f;
                float offsetY = size.Y * 0.5f - local.Y;
                float deltaScale = (oldSize - newSize) / size.Y;
                _position += _cameraObject.Transform.Right * (offsetX * deltaScale)
                    + _cameraObject.Transform.Up * (offsetY * deltaScale);
                _orbitPivot = _position + _cameraObject.Transform.Forward * _orbitDistance;
            }

            SyncClipPlanes();
            UpdateTransform();
            return;
        }

        ApplyDollyZoom(scroll * _orbitDistance * 0.1f);
    }

    /// <summary>
    /// Pivot for an orbit gesture: the selection's bounds/position center when something is selected,
    /// otherwise a point ahead of the camera at the current orbit distance.
    /// </summary>
    private Float3 ComputeOrbitPivot()
    {
        Float3 min = new(float.MaxValue);
        Float3 max = new(float.MinValue);
        bool anyBounds = false;
        int count = 0;
        Float3 positionSum = Float3.Zero;

        foreach (var go in Selection.GetSelected<GameObject>())
        {
            count++;
            positionSum += go.Transform.Position;
            AccumulateRendererBounds(go, ref min, ref max, ref anyBounds);
        }
        if (!anyBounds)
        {
            foreach (var go in Selection.GetSelected<GameObject>())
                AccumulateColliderBounds(go, ref min, ref max, ref anyBounds);
        }

        if (anyBounds) return (min + max) * 0.5f;
        if (count > 0) return positionSum / count;
        return _position + _cameraObject.Transform.Forward * _orbitDistance;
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
            _wasOrbiting = false;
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
        _camera.ProjectionMode = mode;
        if (orthographic)
        {
            float fovRad = _camera.FieldOfView * MathF.PI / 180f;
            _camera.OrthographicSize = MathF.Max(0.1f, 2f * _orbitDistance * MathF.Tan(fovRad * 0.5f));
        }
        SyncClipPlanes();
        _poseVersion++;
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

        _camera.NearClipPlane = 0.1f;
        _camera.FarClipPlane = Math.Clamp(MathF.Max(1000f, _orbitDistance * 100f), 1000f, MaxClipExtent);
    }

    public void SetOrientation(float yaw, float pitch)
    {
        _yaw = yaw;
        _pitch = MathF.Max(-89f, MathF.Min(89f, pitch));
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
