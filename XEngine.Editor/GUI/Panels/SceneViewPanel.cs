using System;
using System.Collections.Generic;
using System.Linq;

using XEngine.OrigamiUI;
using Gizmo = XEngine.OrigamiUI.Gizmo;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Spatial;

using Color = System.Drawing.Color;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.CustomEditors;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.GUI.SceneView.Editors;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;

namespace XEngine.Editor.GUI.Panels;

public class SceneViewPanel : DockPanel, IScriptReloadCleanup
{
    [MenuItem("Window/General/Scene", priority: 5)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(SceneViewPanel));

    public override string Title => Loc.Get("panel.scene");
    public override string Icon => EditorIconBindings.PanelScene;

    private EditorCamera? _editorCamera;
    private readonly GameViewRenderSchedule _renderSchedule = new();

    // Unity 7's Cameras overlay starts at 250x180. The Scene overlay chrome consumes 12px
    // horizontally and 53px vertically, so the camera image keeps its own size separately.
    private const float CameraPreviewMinimumFrameWidth = 250f;
    private const float CameraPreviewMinimumFrameHeight = 180f;
    private const float CameraPreviewMaximumFrameSize = 4000f;
    private const float CameraPreviewFrameChromeWidth = 12f;
    private const float CameraPreviewFrameChromeHeight = 53f;
    private const int CameraPreviewMaximumRenderDimension = 1600;
    private float _cameraPreviewContentWidth = CameraPreviewMinimumFrameWidth - CameraPreviewFrameChromeWidth;
    private float _cameraPreviewContentHeight = CameraPreviewMinimumFrameHeight - CameraPreviewFrameChromeHeight;

    private readonly SceneViewSettings _settings = new();
    private readonly SceneOverlayHost _overlays = new();
    private CameraPreview? _cameraPreview;
    // The preview is a second full pipeline render; without its own schedule it re-rendered on
    // every Scene View frame (editor-camera orbit included, which never changes what the
    // previewed camera sees). Keyed by scene/quality versions + the previewed camera's own
    // transform version. Like Scene/Game, classic rendering must also refresh in edit mode:
    // asynchronous asset readiness does not advance scene or camera edit versions.
    private readonly GameViewRenderSchedule _cameraPreviewSchedule = new();
    private Camera? _previewCamera;
    private bool _previewMatchGameAspect = true;
    private bool _overlaysBuilt;

    internal SceneViewSettings Settings => _settings;
    internal Float2 CameraPreviewContentSize => new(_cameraPreviewContentWidth, _cameraPreviewContentHeight);
    internal Float2 CameraPreviewFrameSize => new(
        _cameraPreviewContentWidth + CameraPreviewFrameChromeWidth,
        _cameraPreviewContentHeight + CameraPreviewFrameChromeHeight);
    private SceneDebugModePopup? _debugModePopup;
    internal SceneDebugModePopup DebugModePopup => _debugModePopup ??= new(this);
    private SceneDrawModesOverlayPopup? _drawModesPopup;
    internal SceneDrawModesOverlayPopup DrawModesPopup => _drawModesPopup ??= new(this);
    private SceneToolsOverlayPopup? _toolsPopup;
    internal SceneToolsOverlayPopup ToolsPopup => _toolsPopup ??= new(this);
    private SceneGridSettingsPopup? _gridSettingsPopup;
    internal SceneGridSettingsPopup GridSettingsPopup => _gridSettingsPopup ??= new(this);
    private SceneGridOverlayPopup? _gridPopup;
    internal SceneGridOverlayPopup GridPopup => _gridPopup ??= new(this);
    internal SceneOverlay? GridOverlay => _overlays.Find("grid");
    internal void CloseGridSettingsForParent(IModal parent) => _gridSettingsPopup?.CloseForParent(parent);
    internal SceneOverlay? ToolsOverlay => _overlays.Find("tools");
    internal SceneOverlay? DrawModesOverlay => _overlays.Find("draw-modes");
    internal void CloseDebugForParent(IModal parent) => _debugModePopup?.CloseForParent(parent);

    // Paper element id of the viewport box, captured during layout. Compared against the hovered
    // element so an overlay under the pointer doesn't also feed camera navigation and picking.
    private int _viewportElementId;

    // The editor camera caches the scene camera + cloned image effects (possibly user types).
    // Release them before a hot-reload so they don't pin the script AssemblyLoadContext.
    public void OnScriptReloadCleanup()
    {
        if (ActiveSceneViewEditor is ColliderSceneEditor or Joint2DSceneEditor or SpriteSkinSceneEditor) DeactivateSceneViewEditor();
        StopTransformDrag();
        _editorCamera?.ReleaseSceneReferences();
        ActiveCamera = null;
        if (ReferenceEquals(ActiveInstance, this)) ActiveInstance = null;
        s_openPanels.Remove(this);
        _cachedOutlineSelectionVersion = -1;
        _cachedOutlineSceneStructureVersion = -1;
        _outlineTargets.Clear();
        _previewCamera = null;
        _cameraPreview?.Dispose();
        _cameraPreview = null;
    }
    private Gizmo.TransformGizmo? _transformGizmo;
    private bool _wasGizmoActive;
    private long _dragSelectionVersion;
    private readonly SceneScaleDragSnapshot _scaleDrag = new();
    private Gizmo.ViewManipulatorGizmo? _viewManipulator;

    /// <summary>The most recently active SceneViewPanel's camera. Used by other panels for "Move to View" etc.</summary>
    public static EditorCamera? ActiveCamera { get; private set; }

    /// <summary>The Scene view that last drew, used to frame Hierarchy double-clicks.</summary>
    public static SceneViewPanel? ActiveInstance { get; private set; }

    private static readonly List<SceneViewPanel> s_openPanels = new();

    /// <summary>Invalidates all open Scene view panels so they re-render on the next frame.</summary>
    internal static void InvalidateAll()
    {
        for (int i = 0; i < s_openPanels.Count; i++)
            s_openPanels[i].InvalidateRender();
        ActiveInstance?.InvalidateRender();
    }

    /// <summary>True when any open Scene view has Gizmos toggled on.</summary>
    internal static bool AnyShowsGizmos
    {
        get
        {
            for (int i = 0; i < s_openPanels.Count; i++)
            {
                if (s_openPanels[i]._settings.ShowGizmos)
                    return true;
            }
            return ActiveInstance?._settings.ShowGizmos == true;
        }
    }

    /// <summary>True when any open Scene view has Unity 7-style Always Refresh enabled.</summary>
    internal static bool AnyAlwaysRefreshEnabled
    {
        get
        {
            for (int i = 0; i < s_openPanels.Count; i++)
            {
                if (s_openPanels[i]._settings.AlwaysRefresh)
                    return true;
            }
            return ActiveInstance?._settings.AlwaysRefresh == true;
        }
    }

    /// <summary>
    /// Unity 7 <c>SceneViewState.m_AlwaysRefresh</c> + <c>IgnoreAlwaysRefreshWhenNotFocused</c>
    /// parity: continuous refresh runs only while the editor window group is focused.
    /// </summary>
    internal bool IsAlwaysRefreshActive(bool windowFocused)
        => _settings.AlwaysRefresh && windowFocused;

    public static ISceneViewEditor? ActiveSceneViewEditor { get; private set; }
    public static GameObject? ActiveSceneViewTarget { get; private set; }

    internal static void ToggleColliderEditor(MonoBehaviour component)
    {
        if (!ColliderSceneEditor.CanEdit(component)) return;
        ToggleComponentEditor(component, ActiveSceneViewEditor is ColliderSceneEditor edit && edit.Target == component);
    }

    internal static void ToggleJointEditor(Joint2D joint)
    {
        if (joint.IsDisposed || Application.IsPlaying) return;
        ToggleComponentEditor(joint, ActiveSceneViewEditor is Joint2DSceneEditor edit && edit.Target == joint);
    }

    internal static void ToggleSkinEditor(SpriteSkin skin)
    {
        if (skin.IsDisposed || Application.IsPlaying) return;
        ToggleComponentEditor(skin, ActiveSceneViewEditor is SpriteSkinSceneEditor edit && edit.Target == skin);
    }

    private static void ToggleComponentEditor(MonoBehaviour component, bool editing)
    {
        if (!IsInOpenScene(component.Scene) ||
            Selection.Count != 1 || !Selection.IsSelected(component.GameObject) ||
            component.GameObject.GetComponentByIdentifier(component.Identifier) != component) return;
        DeactivateSceneViewEditor();
        if (!editing)
        {
            foreach (var panel in s_openPanels)
            {
                panel.StopTransformDrag();
                panel._gizmoActive = false;
            }
            ActiveSceneViewTarget = component.GameObject;
            ActiveSceneViewEditor = component switch
            {
                Joint2D joint => new Joint2DSceneEditor(joint),
                SpriteSkin skin => new SpriteSkinSceneEditor(skin),
                _ => new ColliderSceneEditor(component)
            };
        }
        InvalidateAll();
    }

    public static void UpdateSceneViewEditor()
    {
        var selectedGO = Selection.GetSelected<GameObject>().FirstOrDefault();
        if (ActiveSceneViewEditor is ColliderSceneEditor edit &&
            (Selection.Count != 1 || !ColliderSceneEditor.CanEdit(edit.Target) || !IsInOpenScene(edit.Target.Scene) ||
             selectedGO?.GetComponentByIdentifier(edit.Target.Identifier) != edit.Target))
            DeactivateSceneViewEditor();
        if (ActiveSceneViewEditor is Joint2DSceneEditor tool &&
            (Selection.Count != 1 || tool.Target.IsDisposed || !IsInOpenScene(tool.Target.Scene) ||
             selectedGO?.GetComponentByIdentifier(tool.Target.Identifier) != tool.Target))
            DeactivateSceneViewEditor();
        if (ActiveSceneViewEditor is SpriteSkinSceneEditor skin &&
            (Selection.Count != 1 || skin.Target.IsDisposed || !IsInOpenScene(skin.Target.Scene) ||
             selectedGO?.GetComponentByIdentifier(skin.Target.Identifier) != skin.Target))
            DeactivateSceneViewEditor();
        if (selectedGO == null || selectedGO == ActiveSceneViewTarget)
        {
            if (selectedGO == null && ActiveSceneViewEditor != null) DeactivateSceneViewEditor();
            return;
        }
        var editor = EditorRegistries.FindSceneViewEditor(selectedGO);
        if (editor != null)
        {
            if (ActiveSceneViewEditor?.GetType() == editor.GetType() && ActiveSceneViewTarget == selectedGO) return;
            DeactivateSceneViewEditor();
            ActiveSceneViewEditor = editor;
            ActiveSceneViewTarget = selectedGO;
            ActiveSceneViewEditor.OnActivate(selectedGO);
        }
        else if (ActiveSceneViewEditor != null)
            DeactivateSceneViewEditor();
    }

    public static void DeactivateSceneViewEditor()
    {
        ActiveSceneViewEditor?.OnDeactivate();
        ActiveSceneViewEditor = null;
        ActiveSceneViewTarget = null;
        Runtime.UI.UIGizmos.SuppressedRectGizmoTarget = null;
    }
    private Gizmo.TransformGizmoMode _gizmoMode = Gizmo.TransformGizmoMode.Translate;
    private bool _handToolActive;
    private bool _rectToolActive;
    internal bool IsHandToolActive => _handToolActive;
    internal bool IsRectToolActive => _rectToolActive;
    public static bool ActiveIsRectTool => ActiveInstance?._rectToolActive == true;
    private Rect _viewportAbsoluteRect; // Cached absolute screen rect from layout
    private bool _gizmoActive; // Whether the gizmo should draw (selection exists)

    private readonly RubberBandSelector _rubberBand = new();
    private bool _skipNextClick; // a finished marquee must not also count as a pick click

    // Shift+F focus lock: keep framing the selection until the user navigates the camera.
    private bool _followSelection;
    private bool _hasFollowCenter;
    private Float3 _followLastTargetCenter;

    // Click-through cycling: repeated clicks on roughly the same point step through overlapping hits.
    private Float2 _lastPickPos = new(-10000f, -10000f);
    private readonly List<(GameObject go, float dist)> _pickHits = new();

    // Pose restored from disk by RestoreState; applied the first time the camera is created
    // (the camera itself is constructed lazily inside OnGUI because it needs graphics ready).
    private bool _hasPendingPose;
    private Float3 _pendingPos;
    private float _pendingYaw, _pendingPitch;
    private bool _pendingFrameSelection;

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        if (_editorCamera == null)
        {
            _editorCamera = new EditorCamera();
            if (_hasPendingPose)
            {
                _editorCamera.SetPose(_pendingPos, _pendingYaw, _pendingPitch);
                _hasPendingPose = false;
            }
        }
        ActiveCamera = _editorCamera;
        ActiveInstance = this;
        if (!s_openPanels.Contains(this))
            s_openPanels.Add(this);

        // Shift+F focus lock (Unity parity): track only target translation delta so user can keep
        // orbiting and zooming freely; panning/flying breaks lock cleanly.
        if (_followSelection)
        {
            if (_editorCamera.IsNavigating && !_editorCamera.IsOrbiting)
            {
                _followSelection = false;
                _hasFollowCenter = false;
            }
            else if (TryComputeSelectionCenter(out Float3 currentCenter))
            {
                if (_hasFollowCenter)
                    _editorCamera.TranslatePivot(currentCenter - _followLastTargetCenter);
                _followLastTargetCenter = currentCenter;
                _hasFollowCenter = true;
            }
            else
            {
                _followSelection = false;
                _hasFollowCenter = false;
            }
        }

        if (EditorApplication.Instance?.FindOpenPanel(typeof(AnimationClipWindow)) is AnimationClipWindow clipWindow)
        {
            if (clipWindow.IsRecording)
                AnimationRecording.Instance.Tick(clipWindow.PlaybackTime);
            else if (clipWindow.IsPreviewEnabled && clipWindow.CurrentRoot != null)
                AnimationPreviewSession.Instance.Sync(clipWindow.CurrentClip, clipWindow.PlaybackTime, clipWindow.CurrentRoot);
        }

        GizmoSettings.Install();
        BuildOverlays();
        ApplySettings();

        if (_pendingFrameSelection)
        {
            _pendingFrameSelection = false;
            _editorCamera.FocusSelection();
            InvalidateRender();
        }

        using (paper.Column("sv_root").Size(width, height).Enter())
        {
            // Unity's View Options, Draw Modes, Grid and Tool Settings groups are all dockable
            // overlays. Keep them in the viewport's own coordinate space rather than reserving
            // a second, fixed 26px strip above the Scene image.
            using (paper.Box("sv_view_area").Size(width, height).Enter())
                DrawViewport(paper, font, width, height);
        }
    }

    /// <summary>Invalidate the cached scene render and camera preview (toolbar and overlays call this after a change).</summary>
    internal void InvalidateRender()
    {
        _renderSchedule.Invalidate();
        _cameraPreviewSchedule.Invalidate();
        _lastCameraPreviewRenderTime = double.NegativeInfinity;
    }

    /// <summary>Shared per-view background toggle used by the FX menu and view manipulator.</summary>
    internal void ToggleShowBackground()
    {
        _settings.ShowBackground = !_settings.ShowBackground;
        InvalidateRender();
    }

    /// <summary>Frame the current selection in the active Scene view, including overlay UI.</summary>
    public static void FrameActiveSelection(bool focusPanel = false)
    {
        if (focusPanel)
            EditorApplication.Instance?.FocusPanel(typeof(SceneViewPanel));

        SceneViewPanel? target = ActiveInstance
            ?? EditorApplication.Instance?.FindOpenPanel(typeof(SceneViewPanel)) as SceneViewPanel
            ?? (s_openPanels.Count > 0 ? s_openPanels[0] : null);
        if (target != null)
        {
            if (target._editorCamera != null)
            {
                target.ApplySettings();
                target._editorCamera.FocusSelection();
                target.InvalidateRender();
            }
            else
            {
                target._pendingFrameSelection = true;
            }
            return;
        }

        ActiveCamera?.FocusSelection();
    }

    internal EditorCamera? Camera => _editorCamera;

    /// <summary>Push toolbar state onto the editor camera and the global gizmo settings.</summary>
    private void ApplySettings()
    {
        if (_editorCamera == null) return;

        _editorCamera.ShowGrid = _settings.ShowGrid;
        if (_editorCamera.GridSize != _settings.GridSize)
        {
            _editorCamera.GridSize = _settings.GridSize;
            _renderSchedule.Invalidate();
        }
        _editorCamera.EditorGrid = CreateGridParameters();
        _editorCamera.ShowGizmos = _settings.ShowGizmos;
        _editorCamera.ForceActiveColliderGizmo = ActiveSceneViewEditor is ColliderSceneEditor;
        _editorCamera.UseSceneEffects = _settings.EffectsEnabled;
        _editorCamera.DebugView = _settings.DrawMode;
        _editorCamera.SceneLightingEnabled = _settings.SceneLightingEnabled;
        _editorCamera.Camera.ClearFlags = _settings.ShowBackground
            ? CameraClearFlags.Skybox
            : CameraClearFlags.SolidColor;
        if (!_settings.ShowBackground)
            _editorCamera.Camera.ClearColor = new XEngine.Vector.Color(0.22f, 0.22f, 0.22f, 1f);
        _editorCamera.Set2DMode(_settings.Is2D, _settings.ViewOrthographic);
    }

    private EditorGridParameters CreateGridParameters()
    {
        EditorGridAxis? axisOverride = _settings.Is2D ? EditorGridAxis.Z : null;
        if (!TryGetTransformGizmoPivot(out _, out Float3 pivot))
            return _settings.CreateGridParameters(Float3.Zero, hasHandle: false, axisOverride);

        return _settings.CreateGridParameters(pivot, hasHandle: true, axisOverride);
    }

    /// <summary>
    /// Resolve one handle subject for the transform gizmo and nearest-grid mode. The active
    /// GameObject supplies the Pivot/local reference; Center mode averages the selected objects.
    /// </summary>
    private bool TryGetTransformGizmoPivot(out GameObject anchor, out Float3 pivot)
    {
        var selection = Selection.Selected;
        GameObject? first = null;
        GameObject? active = Selection.GetActiveAs<GameObject>();
        bool activeIsSelected = false;
        Float3 sum = Float3.Zero;
        int count = 0;

        for (int i = 0; i < selection.Count; i++)
        {
            if (selection[i] is not GameObject go) continue;
            first ??= go;
            activeIsSelected |= ReferenceEquals(active, go);
            sum += GetObjectGizmoPosition(go);
            count++;
        }

        if (first == null)
        {
            anchor = null!;
            pivot = Float3.Zero;
            return false;
        }

        anchor = activeIsSelected ? active! : first;
        pivot = _settings.Pivot == PivotMode.Center ? sum / count : GetObjectGizmoPosition(anchor);
        return true;
    }

    private static Float3 GetObjectGizmoPosition(GameObject go)
    {
        if (TryResolveUiParentToWorld(go, out GameCanvas canvas, out RectTransform rt, out _))
        {
            canvas.RebuildIfDirty();
            Float4x4 itemModel = canvas.CanvasToWorld * canvas.BuildRectModel(rt);
            return Float4x4.TransformPoint(Float3.Zero, itemModel);
        }
        return go.Transform.Position;
    }

    private static bool TryResolveUiParentToWorld(GameObject go, out GameCanvas canvas, out RectTransform rt, out Float4x4 parentToWorld)
    {
        canvas = null!;
        rt = null!;
        parentToWorld = Float4x4.Identity;
        if (go.RectTransform is not { } rect) return false;
        GameCanvas? owner = go.GetComponentInParent<GameCanvas>(includeSelf: true);
        if (owner == null || ReferenceEquals(go, owner.GameObject)) return false;

        canvas = owner;
        rt = rect;
        GameObject? parentGo = go.Parent;
        if (parentGo != null && !ReferenceEquals(parentGo, owner.GameObject) && parentGo.RectTransform is { } prt)
        {
            Rect pcr = prt.ComputedRect;
            Float2 pp = prt.Pivot;
            float pPivotX = pcr.Min.X + pp.X * pcr.Size.X;
            float pPivotY = pcr.Min.Y + pp.Y * pcr.Size.Y;
            Float4x4 parentModel = owner.BuildRectModel(prt);
            parentToWorld = owner.CanvasToWorld * (parentModel * Float4x4.CreateTranslation(new Float3(-pPivotX, -pPivotY, 0f)));
        }
        else
        {
            parentToWorld = owner.CanvasToWorld;
        }
        return true;
    }

    // The gear menu keeps the coarse view options; the toolbar owns the day-to-day toggles.
    public override float HeaderWidth => 28f;
    public override void OnHeaderContent(Paper paper, float width, float height)
    {
        EditorGUI.HeaderIconButton(paper, "sv_hdr_settings", EditorIcons.Gear, () =>
            Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
            {
                b.Header(Loc.Get("panel.scene"));
                b.Toggle(Loc.Get("scene.show_grid"),
                    () => { _settings.ShowGrid = !_settings.ShowGrid; _renderSchedule.Invalidate(); },
                    () => _settings.ShowGrid);
                b.Toggle(Loc.Get("scene.show_gizmos"),
                    () => { _settings.ShowGizmos = !_settings.ShowGizmos; _renderSchedule.Invalidate(); },
                    () => _settings.ShowGizmos);
                b.Toggle(Loc.Get("scene.selection_outline"),
                    () => { _settings.ShowSelectionOutline = !_settings.ShowSelectionOutline; _renderSchedule.Invalidate(); },
                    () => _settings.ShowSelectionOutline);
                b.Separator();
                b.Item(Loc.Get("overlay.reset_layout"), _overlays.ResetLayout, icon: EditorIcons.RotateLeft);
            }));
    }

    // ================================================================
    //  Overlays
    // ================================================================

    private void BuildOverlays()
    {
        if (_overlaysBuilt) return;
        _overlaysBuilt = true;

        _overlays.Add(new SceneOverlay("tools", Loc.Get("overlay.tools"),
            EditorIcons.ArrowsUpDownLeftRight, DrawToolsOverlay)
        {
            Corner = OverlayCorner.TopLeft,
            Offset = new Float2(12, 48),
            // Intrinsic 37px buttons plus 3px per side; custom toolbars may be wider.
            Width = 0,
            VerticalToolbar = true,
            DockZone = OverlayDockZone.LeftColumn,
            DockSection = OverlayDockSection.Before,
            DockIndex = 0,
            CollapsedIconProvider = dpi => ActiveSceneViewEditor is ColliderSceneEditor
                ? ColliderEditor.EditIcon : SceneTransformToolIcons.Get(CurrentToolIcon, false, dpi),
            ObserveCollapsedTrigger = (paper, trigger) => ToolsPopup.Observe(paper, trigger),
            ToggleCollapsedPopup = () => ToolsPopup.Toggle(),
            CompactHandle = true,
            IconDraw = SceneViewIcons.Tools,
        });

        _overlays.Add(new SceneOverlay("tool-settings", Loc.Get("overlay.tool_settings"),
            EditorIcons.Sliders, (paper, font) => SceneViewToolbar.DrawToolSettingsBody(paper, font, _settings))
        {
            Corner = OverlayCorner.TopLeft,
            Offset = new Float2(12, 12),
            HorizontalToolbar = true,
            DockZone = OverlayDockZone.TopToolbar,
            DockSection = OverlayDockSection.Before,
            DockIndex = 0,
            IconDraw = SceneViewIcons.ToolSettings,
        });

        _overlays.Add(new SceneOverlay("view-options", Loc.Get("overlay.view_options"),
            EditorIcons.Sliders, (paper, font) => SceneViewToolbar.DrawViewOptionsBody(paper, font, this, _settings, _overlays))
        {
            Corner = OverlayCorner.TopRight,
            Offset = new Float2(12, 12),
            HorizontalToolbar = true,
            DockZone = OverlayDockZone.TopToolbar,
            DockSection = OverlayDockSection.After,
            DockIndex = 0,
            IconDraw = SceneViewIcons.ViewOptions,
        });

        _overlays.Add(new SceneOverlay("draw-modes", Loc.Get("overlay.draw_modes"),
            EditorIcons.Cube, (paper, font) => SceneViewToolbar.DrawDrawModesBody(paper, font, this, _settings))
        {
            Corner = OverlayCorner.TopLeft,
            Offset = new Float2(12, 84),
            HorizontalToolbar = true,
            DockZone = OverlayDockZone.TopToolbar,
            DockSection = OverlayDockSection.After,
            DockIndex = 1,
            IconDraw = SceneViewIcons.DrawModes,
            CollapsedIconProvider = dpi => SceneViewToolbar.CollapsedDrawModeIcon(_settings, dpi),
            ObserveCollapsedTrigger = (paper, trigger) => DrawModesPopup.Observe(paper, trigger),
            ToggleCollapsedPopup = () => DrawModesPopup.Toggle(),
        });

        _overlays.Add(new SceneOverlay("grid", Loc.Get("overlay.grid_and_snap"),
            EditorIcons.BorderAll, DrawGridSnapOverlay)
        {
            Corner = OverlayCorner.TopLeft,
            Offset = new Float2(12, 100),
            HorizontalToolbar = true,
            DockZone = OverlayDockZone.TopToolbar,
            DockSection = OverlayDockSection.Before,
            DockIndex = 1,
            IconDraw = SceneViewIcons.GridAndSnap,
            CollapsedIconProvider = dpi => SceneToolbarControlIcons.Get(SceneToolbarControl.Grid, false, dpi),
            ObserveCollapsedTrigger = (paper, trigger) => GridPopup.Observe(paper, trigger),
            ToggleCollapsedPopup = () => GridPopup.Toggle(),
        });

        _overlays.Add(new SceneOverlay("cameras", Loc.Get("overlay.cameras"),
            EditorIcons.Camera, DrawCameraPreviewOverlay)
        {
            Corner = OverlayCorner.BottomRight,
            Offset = new Float2(12, 12),
            Width = CameraPreviewFrameSize.X,
            Collapsed = true,
            IconDraw = SceneViewIcons.CameraPreview,
            ContextMenu = menu => menu.Toggle(Loc.Get("overlay.match_game_aspect"),
                () => _previewMatchGameAspect = !_previewMatchGameAspect, () => _previewMatchGameAspect),
        });

        _overlays.Add(new SceneOverlay("collider", Loc.Get("inspector.collider.edit"),
            EditorIcons.VectorSquare, (paper, _) => (ActiveSceneViewEditor as ColliderSceneEditor)?.DrawFields(paper))
        {
            IsAvailable = () => ActiveSceneViewEditor is ColliderSceneEditor,
            ShowInOverlayBar = false,
            Corner = OverlayCorner.BottomLeft,
            Offset = new Float2(54, 48),
            Width = 286,
        });
        _overlays.CaptureDefaults();
    }

    // The active scene-view editor may replace the default gizmo-mode buttons with its own toolbar.
    private void DrawToolsOverlay(Paper paper, Scribe.FontFile font) => DrawToolsContent(paper, font, false);

    internal SceneTransformToolIcon CurrentToolIcon => _handToolActive
        ? SceneTransformToolIcon.Hand
        : _rectToolActive
            ? SceneTransformToolIcon.Rect
            : _gizmoMode switch
            {
                Gizmo.TransformGizmoMode.Rotate => SceneTransformToolIcon.Rotate,
                Gizmo.TransformGizmoMode.ScaleAll => SceneTransformToolIcon.Scale,
                Gizmo.TransformGizmoMode.Universal => SceneTransformToolIcon.Transform,
                _ => SceneTransformToolIcon.Move,
            };

    internal void DrawToolsContent(Paper paper, Scribe.FontFile font, bool horizontal)
    {
        var sceneEditor = ActiveSceneViewEditor;
        bool suppressDefault = sceneEditor != null && sceneEditor.DrawToolbar(paper, "sv_sce", font);
        var selected = Selection.Count == 1 ? Selection.Selected[0] as GameObject : null;
        bool showCollider = selected is { IsDisposed: false } && IsInOpenScene(selected.Scene) && HasEditableCollider(selected);
        bool editing = sceneEditor is ColliderSceneEditor;
        if (!suppressDefault)
            DrawDefaultToolbar(paper, horizontal, showCollider, editing);
        if (showCollider)
            ToolButton(paper, "sv_collider_btn", ColliderEditor.EditIcon, horizontal, editing, false, true)
                .Tooltip(Loc.Get(editing ? "inspector.collider.finish" : "inspector.collider.edit"))
                .OnClick((panel: this, selected, horizontal), static (state, e) =>
                {
                    if (state.horizontal) state.panel._toolsPopup?.Close();
                    state.panel.ChooseCollider(state.selected!, e.PointerPosition);
                });
    }

    // Re-read the components even when selection hasn't changed (Add Component, Remove, Undo).
    private readonly List<MonoBehaviour> _toolComponents = new();

    private bool HasEditableCollider(GameObject selected)
    {
        selected.GetComponents(_toolComponents);
        bool found = _toolComponents.Exists(static component => ColliderSceneEditor.CanEdit(component));
        _toolComponents.Clear();
        return found;
    }

    private void ChooseCollider(GameObject selected, Float2 pointer)
    {
        if (selected.IsDisposed || Selection.Count != 1 || !Selection.IsSelected(selected)) return;
        if (ActiveSceneViewEditor is ColliderSceneEditor active && active.Target.GameObject == selected)
        {
            ToggleColliderEditor(active.Target);
            return;
        }

        selected.GetComponents(_toolComponents);
        _toolComponents.RemoveAll(static component => !ColliderSceneEditor.CanEdit(component));
        if (_toolComponents.Count == 1)
            ToggleColliderEditor(_toolComponents[0]);
        else if (_toolComponents.Count > 1)
        {
            // Keep menu actions bound to component instances, including repeated shapes.
            var choices = _toolComponents.ToArray();
            Origami.ContextMenu(pointer.X, pointer.Y, menu =>
            {
                menu.Header(Loc.Get("inspector.collider.edit"));
                for (int i = 0; i < choices.Length; i++)
                {
                    var component = choices[i];
                    menu.Item($"{i + 1}. {PropertyGridUtils.NicifyName(component.GetType().Name)}",
                        () => ToggleColliderEditor(component));
                }
            });
        }
        _toolComponents.Clear();
    }

    private void DrawGridSnapOverlay(Paper paper, Scribe.FontFile font)
        => SceneViewToolbar.DrawGridStrip(paper, font, this, _settings);

    private void DrawCameraPreviewOverlay(Paper paper, Scribe.FontFile font)
    {
        List<Camera> cameras = CollectSceneCameras();
        Camera? camera = FindPreviewCamera(cameras);

        using (paper.Row("sv_cp_head").Height(22).RowBetween(4).Enter())
        {
            paper.Box("sv_cp_icon").Width(14).Height(22).IsNotInteractable()
                .Icon(paper, SceneViewIcons.Camera, EditorTheme.Ink300, size: 12f);

            if (cameras.Count == 0)
            {
                paper.Box("sv_cp_none").Width(UnitValue.Stretch()).Height(22).IsNotInteractable()
                    .Text(Loc.Get("overlay.no_cameras"), font).TextColor(EditorTheme.InkDim)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            }
            else
            {
                string[] names = new string[cameras.Count];
                int selected = 0;
                for (int i = 0; i < cameras.Count; i++)
                {
                    names[i] = cameras[i].GameObject?.Name ?? $"Camera {i}";
                    if (camera != null && ReferenceEquals(cameras[i], camera)) selected = i;
                }

                using (paper.Box("sv_cp_dd").Width(UnitValue.Stretch()).Height(22).Enter())
                    Origami.Dropdown(paper, "sv_cp_cam", selected, i =>
                    {
                        if ((uint)i < (uint)cameras.Count)
                            _previewCamera = cameras[i];
                    }, names).Width(UnitValue.Stretch()).Height(22).Show();
            }
        }

        var texture = _cameraPreview?.Texture;
        float previewWidth = _cameraPreviewContentWidth;
        float previewHeight = _cameraPreviewContentHeight;
        var box = paper.Box("sv_cp_img").Width(previewWidth).Height(previewHeight).Rounded(4)
            .BackgroundColor(Color.Black);
        if (texture == null || texture.IsDisposed)
        {
            box.Text(Loc.Get("overlay.no_preview"), font).TextColor(EditorTheme.InkDim)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
        }
        else
        {
            Texture2D captured = texture;
            box.OnPostLayout((handle, _) => paper.Draw(ref handle, (canvas, r) =>
            {
                if (captured.IsDisposed) return;
                float x = (float)r.Min.X, y = (float)r.Min.Y;
                float width = (float)r.Size.X, height = (float)r.Size.Y;
                float targetAspect = captured.Width / (float)Math.Max(1u, captured.Height);
                float fittedWidth = width, fittedHeight = height;
                if (width / MathF.Max(1f, height) > targetAspect)
                {
                    fittedWidth = height * targetAspect;
                    x += (width - fittedWidth) * 0.5f;
                }
                else
                {
                    fittedHeight = width / MathF.Max(0.1f, targetAspect);
                    y += (height - fittedHeight) * 0.5f;
                }
                canvas.ClearBrush();
                canvas.SetBrushTexture(captured);
                canvas.SetBrushTextureTransform(RenderTargetPreview.Transform(x, y, fittedWidth, fittedHeight));
                canvas.RoundedRectFilled(x, y, fittedWidth, fittedHeight, 2, Color.White);
                canvas.ClearBrushTexture();
            }));
        }

        using (box.Enter())
            paper.Box("sv_cp_resize")
                .PositionType(PositionType.SelfDirected)
                .Position(MathF.Max(0f, previewWidth - 14f), MathF.Max(0f, previewHeight - 14f))
                .Size(14, 14).Rounded(3).BackgroundColor(Color.FromArgb(150, 0, 0, 0))
                .Icon(paper, SceneViewIcons.Grip, EditorTheme.Ink300, size: 8f)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Cursor(PaperCursor.ResizeNWSE)
                .CursorDragging(PaperCursor.ResizeNWSE)
                .OnDragging(e => ResizeCameraPreview((float)e.Delta.X, (float)e.Delta.Y));
    }

    /// <summary>
    /// Camera the overlay previews: the last dropdown pick if it is still in the scene, otherwise
    /// the tagged Main Camera, otherwise the first scene camera. Selection is not required.
    /// </summary>
    private Camera? FindPreviewCamera() => FindPreviewCamera(CollectSceneCameras());

    private Camera? FindPreviewCamera(List<Camera> cameras)
    {
        if (_previewCamera != null && !_previewCamera.IsDisposed && _previewCamera.GameObject != null
            && cameras.Contains(_previewCamera))
            return _previewCamera;

        _previewCamera = PreferredSceneCamera(cameras);
        return _previewCamera;
    }

    private static bool IsInOpenScene(Scene? scene)
        => scene != null && !scene.IsDisposed
           && (ReferenceEquals(scene, Scene.Current)
               || Runtime.SceneManagement.SceneManager.IsSceneLoaded(scene)
               || scene.IsDontDestroyOnLoadScene);

    internal static List<Camera> CollectSceneCameras()
    {
        if (PrefabEditingMode.IsEditing || Runtime.SceneManagement.SceneManager.SceneCount <= 1)
            return CollectSceneCameras(Scene.Current);

        var list = new List<Camera>();
        for (int s = 0; s < Runtime.SceneManagement.SceneManager.SceneCount; s++)
        {
            Scene loaded = Runtime.SceneManagement.SceneManager.GetSceneAt(s);
            if (!loaded.IsDisposed && loaded.IsLoaded)
                loaded.CollectEnabledCameras(list);
        }
        if (Runtime.SceneManagement.SceneManager.GetDontDestroyOnLoadScene() is { IsDisposed: false } ddol)
            ddol.CollectEnabledCameras(list);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            GameObject? go = list[i].GameObject;
            if (go == null || go.HideFlags.HasFlag(HideFlags.HideAndDontSave)) list.RemoveAt(i);
        }
        return list;
    }

    /// <summary>Enabled scene cameras for the camera preview overlay. Runs every frame the overlay is
    /// open, so it reads the scene's camera registry instead of walking all objects (~4 ms at 100k
    /// objects). Cameras on disabled objects or with the component disabled are not listed.</summary>
    internal static List<Camera> CollectSceneCameras(Scene? scene)
    {
        var list = new List<Camera>();
        if (scene == null) return list;
        scene.CollectEnabledCameras(list);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            GameObject? go = list[i].GameObject;
            if (go == null || go.HideFlags.HasFlag(HideFlags.HideAndDontSave)) list.RemoveAt(i);
        }
        return list;
    }

    internal static Camera? PreferredSceneCamera(List<Camera> cameras)
    {
        foreach (Camera camera in cameras)
        {
            if (camera.GameObject != null && camera.GameObject.CompareTag("Main Camera"))
                return camera;
        }
        return cameras.Count > 0 ? cameras[0] : null;
    }

    private void DrawDefaultToolbar(Paper paper, bool horizontal, bool showCollider, bool editingCollider)
    {
        Tool("sv_hand_btn", SceneTransformToolIcon.Hand, !editingCollider && _handToolActive,
            (panel: this, mode: Gizmo.TransformGizmoMode.Translate), static (s, _) => s.panel.SetHandTool(), true, false);
        Tool("sv_move_btn", SceneTransformToolIcon.Move, !editingCollider && !_handToolActive && !_rectToolActive && _gizmoMode == Gizmo.TransformGizmoMode.Translate,
            (panel: this, mode: Gizmo.TransformGizmoMode.Translate), static (s, _) => s.panel.SetGizmoMode(s.mode), false, false);
        Tool("sv_rotate_btn", SceneTransformToolIcon.Rotate, !editingCollider && !_handToolActive && !_rectToolActive && _gizmoMode == Gizmo.TransformGizmoMode.Rotate,
            (panel: this, mode: Gizmo.TransformGizmoMode.Rotate), static (s, _) => s.panel.SetGizmoMode(s.mode), false, false);
        Tool("sv_scale_btn", SceneTransformToolIcon.Scale, !editingCollider && !_handToolActive && !_rectToolActive && _gizmoMode == Gizmo.TransformGizmoMode.ScaleAll,
            (panel: this, mode: Gizmo.TransformGizmoMode.ScaleAll), static (s, _) => s.panel.SetGizmoMode(s.mode), false, false);
        Tool("sv_rect_btn", SceneTransformToolIcon.Rect, !editingCollider && !_handToolActive && _rectToolActive,
            (panel: this, mode: Gizmo.TransformGizmoMode.Translate), static (s, _) => s.panel.SetRectTool(), false, false);
        Tool("sv_universal_btn", SceneTransformToolIcon.Transform, !editingCollider && !_handToolActive && !_rectToolActive && _gizmoMode == Gizmo.TransformGizmoMode.Universal,
            (panel: this, mode: Gizmo.TransformGizmoMode.Universal), static (s, _) => s.panel.SetGizmoMode(s.mode), false, !showCollider);

        void Tool(string id, SceneTransformToolIcon icon, bool active,
            (SceneViewPanel panel, Gizmo.TransformGizmoMode mode) state,
            Action<(SceneViewPanel panel, Gizmo.TransformGizmoMode mode), PaperUI.Events.ClickEvent> onClick,
            bool first, bool last)
        {
            ToolButton(paper, id, SceneTransformToolIcons.Get(icon, active, paper.DpiScale), horizontal, active, first, last)
                .OnClick(state, onClick);
        }
    }

    private static ElementBuilder ToolButton(Paper paper, string id, IOrigamiIcon icon, bool horizontal,
        bool active, bool first, bool last)
    {
        var chrome = EditorTheme.SceneViewChrome;
        Color iconTint = active
            ? (EditorTheme.IsLight ? EditorTheme.Ink500 : Color.White)
            : EditorTheme.Ink300;
        var button = paper.Box(id).Size(horizontal ? 32 : 37, chrome.ControlHeight)
            .BackgroundColor(active ? chrome.ButtonChecked : chrome.ButtonNormal)
            .Hovered.BackgroundColor(active ? chrome.ButtonCheckedHover : chrome.ButtonHover).End()
            .Icon(paper, icon, iconTint, size: 16);
        if (horizontal)
        {
            if (first) button.RoundedLeft(2);
            if (last) button.RoundedRight(2);
        }
        else
        {
            if (first) button.RoundedTop(3);
            if (last) button.RoundedBottom(3);
        }
        return button;
    }

    private void DrawViewport(Paper paper, Scribe.FontFile font, float width, float height)
    {
        if (_editorCamera == null || width <= 0 || height <= 0) return;

        uint rtWidth = (uint)MathF.Max(1, width);
        uint rtHeight = (uint)MathF.Max(1, height);
        _editorCamera.EnsureRenderTarget(rtWidth, rtHeight);
        PublishGizmoFadeReference(rtHeight);

        var scene = Scene.Current;
        var rt = _editorCamera.RenderTarget;

        if (scene == null)
        {
            // No scene show message and create button
            using (paper.Column("sv_no_scene")
                .Size(width, height)
                .BackgroundColor(EditorTheme.Neutral300)
                .Enter())
            {
                paper.Box("sv_no_scene_spacer");

                paper.Box("sv_no_scene_text")
                    .Height(30)
                    .Text(Loc.Get("hierarchy.no_scene_loaded"), font)
                    .TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSize)
                    .Alignment(TextAlignment.MiddleCenter);

                using (paper.Row("sv_no_scene_btn_row")
                    .Height(30).RowBetween(8)
                    .Enter())
                {
                    paper.Box("sv_btn_spacer_l");
                    Origami.Button(paper, "sv_create_scene", $"{EditorIcons.Plus}  {Loc.Get("hierarchy.new_scene")}", () => CreateAndLoadDefaultScene()).Width(120).Show();
                    paper.Box("sv_btn_spacer_r");
                }

                paper.Box("sv_no_scene_spacer2");
            }
            return;
        }

        // Update scene view editor registry based on selection
        UpdateSceneViewEditor();

        // Camera nav and gizmo drags must run *before* the RT cache check. Wheel zoom is a
        // one-frame event and the editor does not keep presenting after it (AnimatedBackground
        // is off), so applying input after the blit left the zoom in camera state but never
        // redrew the viewport until the next click.
        bool sceneEditorConsumedInput = false;
        bool sceneEditorSuppressesGizmo = false;
        bool gizmoMoved = false;
        bool cameraMoved = false;
        bool dueForRender = false;
        bool isHovered = IsViewportHovered(paper);
        bool prevWorldSpace = GameCanvas.EditorWorldSpaceOverride;
        GameCanvas.EditorWorldSpaceOverride = true;
        bool shortcutsBlocked = paper.WantsCaptureKeyboard || GizmosWindow.IsAnyOpen || ContextMenu.IsOpen || Modal.IsOpen;
        try
        {
            var activeSceneEditor = ActiveSceneViewEditor;
            sceneEditorSuppressesGizmo = _handToolActive || activeSceneEditor?.SuppressesTransformGizmo == true;
            if (activeSceneEditor != null && _editorCamera != null && !_handToolActive
                && !_editorCamera.IsNavigating && !Input.IsAltPressed)
            {
                var cam = _editorCamera.Camera;
                if (cam != null)
                {
                    Float2 mouseLocal = paper.PointerPos - new Float2((float)_viewportAbsoluteRect.Min.X, (float)_viewportAbsoluteRect.Min.Y);
                    Float2 viewSize = new Float2(width, height);
                    Ray mouseRay = cam.ScreenPointToRay(mouseLocal, viewSize);
                    Rect viewport = new Rect(0, 0, (float)viewSize.X, (float)viewSize.Y);
                    if (activeSceneEditor is ColliderSceneEditor colliderEditor)
                        colliderEditor.Snap = _settings.MoveSnapEnabled || Input.IsCtrlPressed ? _settings.MoveSnapSizes : Float3.Zero;
                    else if (activeSceneEditor is Joint2DSceneEditor jointEditor)
                        jointEditor.Snap = _settings.MoveSnapEnabled || Input.IsCtrlPressed ? _settings.MoveSnapSizes : Float3.Zero;
                    sceneEditorConsumedInput = activeSceneEditor.OnSceneInput(cam, scene, viewport, mouseRay, mouseLocal, isHovered);
                }
            }

            if (!sceneEditorConsumedInput)
            {
                float dt = (float)Time.UnscaledDeltaTime;
                cameraMoved = _editorCamera.ProcessInput(
                    dt, isHovered, paper.PointerPos,
                    new Float2((float)_viewportAbsoluteRect.Min.X, (float)_viewportAbsoluteRect.Min.Y),
                    new Float2(width, height),
                    handToolActive: _handToolActive,
                    allowFocusShortcut: !shortcutsBlocked);

                // Wheel and drag gestures follow the pointer. Arrow keys stay with the focused panel.
                if (!shortcutsBlocked)
                    cameraMoved |= HandleArrowNavigation(paper, _editorCamera, dt);
                if (cameraMoved)
                    _renderSchedule.Invalidate();
            }

            if (!sceneEditorConsumedInput && !sceneEditorSuppressesGizmo)
                gizmoMoved = UpdateTransformGizmo(paper, scene, width, height);
            else if (_handToolActive)
            {
                _gizmoActive = false;
                StopTransformDrag();
            }

            // Re-project UI Rect Tool handles AFTER camera navigation & gizmo transforms so the
            // screen-space blue outline and 4 corner dots stay locked to the rendered UI with 0 lag.
            if (activeSceneEditor is UISceneEditor uiOverlayEditor && _editorCamera.Camera is { } overlayCam)
            {
                uiOverlayEditor.RefreshOverlay(overlayCam, new Rect(0, 0, width, height));
                Runtime.UI.UIGizmos.SuppressedRectGizmoTarget = uiOverlayEditor.ActiveOverlayTarget;
            }
            else
            {
                Runtime.UI.UIGizmos.SuppressedRectGizmoTarget = null;
            }

            // Refresh after transform input so nearest-plane mode follows the active handle now.
            _editorCamera.EditorGrid = CreateGridParameters();

            // A scene editor draws hover-reactive handles every frame, so keep the cached RT fresh
            // while the pointer is over the viewport - not only on frames it consumed input (idle
            // hover no longer consumes, see UISceneEditor.OnSceneInput).
            if (sceneEditorConsumedInput || (activeSceneEditor != null && isHovered))
                _renderSchedule.Invalidate();

            // Play mode repaints the Scene View every frame when Scene is the visible view.
            // When GameView is *concurrently* visible side-by-side during Play mode, avoid doubling
            // background continuous renders while still honoring explicit edits, selection changes,
            // camera movement, 2D toggles, and Hierarchy double-click framing.
            bool pauseContinuousForGameView = Runtime.Application.IsPlaying
                && GameViewPanel.IsPaintedRecently;
            bool windowFocused = EditorApplication.Instance?.IsWindowGroupActive ?? Window.IsFocused;
            bool continuous = !pauseContinuousForGameView && (Runtime.Application.IsPlaying
                || !EditorSettings.Instance.OnDemandRendering
                || IsAlwaysRefreshActive(windowFocused));
            long combinedStructVer = scene.StructureVersion;
            if (!PrefabEditingMode.IsEditing && Runtime.SceneManagement.SceneManager.SceneCount > 1)
            {
                for (int s = 0; s < Runtime.SceneManagement.SceneManager.SceneCount; s++)
                {
                    Scene loaded = Runtime.SceneManagement.SceneManager.GetSceneAt(s);
                    if (!loaded.IsDisposed && loaded.IsLoaded)
                        combinedStructVer = (combinedStructVer * 31L) ^ loaded.StructureVersion;
                }
            }
            long sceneVersion = EditorSceneManager.ChangeVersion ^ (combinedStructVer << 24);
            bool scheduled = _renderSchedule.ShouldRender(
                continuous,
                scene,
                sceneVersion,
                QualitySettings.Version,
                (int)rtWidth,
                (int)rtHeight,
                Selection.ChangeVersion + ((long)_editorCamera.PoseVersion << 20));
            dueForRender = EditorViewportRenderGate.ShouldRender(
                panelVisible: true,
                hostVisible: Window.IsVisible,
                width: (int)rtWidth,
                height: (int)rtHeight,
                scheduled: scheduled) || gizmoMoved || cameraMoved;

            if (dueForRender)
            {
                using var profilerScope = EditorProfiler.BeginCpuScope("SceneView");
                PublishSelectionOutlineTargets(scene);
                DrawSelectionGizmos();
                FrameDebugger.BeginTargetScope(FrameDebuggerScopeKind.SceneView);
                try
                {
                    _editorCamera.Render(scene);
                }
                finally
                {
                    FrameDebugger.EndTargetScope();
                }
            }
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogError($"[SceneView] Scene render/input threw and was skipped: {ex.Message}\n{ex.StackTrace}");
        }
        finally
        {
            GameCanvas.EditorWorldSpaceOverride = prevWorldSpace;
        }

        if (dueForRender)
        {
            int poseVersion = _editorCamera.PoseVersion;
            bool navigatingEditorCamera = !Runtime.Application.IsPlaying
                && (cameraMoved || (_hasLastPreviewEditorPoseVersion && poseVersion != _lastPreviewEditorPoseVersion));
            _lastPreviewEditorPoseVersion = poseVersion;
            _hasLastPreviewEditorPoseVersion = true;
            using var previewScope = EditorProfiler.BeginCpuScope("CameraPreview");
            RenderCameraPreviewCore(
                deferContinuousWhileNavigating: navigatingEditorCamera,
                editIdleIntervalSeconds: EditModeIdleCameraPreviewIntervalSeconds);
        }

        if (rt is { IsDisposed: false, MainTexture: { IsDisposed: false } displayTexture })
        {
            CreateViewportElement(paper, width, height)
                .OnPostLayout((handle, rect) =>
                {
                    // Cache absolute rect for gizmo coordinate space
                    _viewportAbsoluteRect = rect;
                    _viewportElementId = handle.Data.ID;

                    // Draw RT
                    paper.Draw(ref handle, (canvas, r) =>
                    {
                        if (displayTexture.IsDisposed) return;
                        float rx = (float)r.Min.X;
                        float ry = (float)r.Min.Y;
                        float rw = (float)r.Size.X;
                        float rh = (float)r.Size.Y;

                        // Top corners stay square so the viewport butts flush against the panel header;
                        // only the bottom two are rounded.
                        float rnd = EditorTheme.Roundness;

                        // Camera target orientation depends on the raster backend.
                        canvas.ClearBrush();
                        canvas.SetBrushTexture(displayTexture);
                        canvas.SetBrushTextureTransform(
                            RenderTargetPreview.Transform(rx, ry, rw, rh));
                        canvas.RoundedRectFilled(rx, ry, rw, rh, 0, 0, rnd, rnd, Color.White);
                        canvas.ClearBrushTexture();

                        // Inset the border by half its width so the full stroke sits on top of the texture edge.
                        canvas.RoundedRect(rx + 1, ry + 1, rw - 2, rh - 2, 0, 0, rnd, rnd);
                        bool recording = AnimationRecording.Instance.IsRecording;
                        canvas.SetStrokeColor(recording ? EditorTheme.Red500 : EditorTheme.BorderSoft);
                        canvas.SetStrokeWidth(recording ? 4 : 1);
                        canvas.Stroke();
                    });

                    // Draw transform gizmo as 2D overlay (hidden when a scene editor consumes input
                    // or replaces the transform tools outright, e.g. the UI rect handles)
                    if (_transformGizmo != null && _gizmoActive && !sceneEditorConsumedInput && !sceneEditorSuppressesGizmo)
                    {
                        paper.DrawForeground(ref handle, (canvas2, r2) =>
                        {
                            _transformGizmo.Draw(canvas2);
                        });
                    }

                    // Draw scene view editor overlay
                    var sceneEditorOverlay = ActiveSceneViewEditor;
                    if (sceneEditorOverlay != null)
                    {
                        paper.DrawForeground(ref handle, (canvas2, r2) =>
                        {
                            // A shared tool may receive input from several views before Paper paints.
                            if (sceneEditorOverlay is ColliderSceneEditor collider)
                                collider.DrawOverlayForCamera(canvas2, r2, _editorCamera.Camera);
                            else if (sceneEditorOverlay is Joint2DSceneEditor joint)
                                joint.DrawOverlayForCamera(canvas2, r2, _editorCamera.Camera);
                            else if (sceneEditorOverlay is SpriteSkinSceneEditor skin)
                                skin.DrawOverlayForCamera(canvas2, r2, _editorCamera.Camera);
                            else
                                sceneEditorOverlay.DrawOverlay(canvas2, r2);
                        });
                    }

                    if (_rubberBand.Active)
                    {
                        paper.DrawForeground(ref handle, (canvas2, r2) =>
                        {
                            float ox = (float)r2.Min.X, oy = (float)r2.Min.Y;
                            float x = ox + MathF.Min(_rubberBand.Start.X, _rubberBand.End.X);
                            float y = oy + MathF.Min(_rubberBand.Start.Y, _rubberBand.End.Y);
                            float w2 = MathF.Abs(_rubberBand.End.X - _rubberBand.Start.X);
                            float h2 = MathF.Abs(_rubberBand.End.Y - _rubberBand.Start.Y);
                            canvas2.RectFilled(x, y, w2, h2, Color.FromArgb(40, 74, 144, 226));
                            canvas2.SetStrokeColor(Color.FromArgb(200, 74, 144, 226));
                            canvas2.SetStrokeWidth(1f);
                            canvas2.BeginPath();
                            canvas2.Rect(x, y, w2, h2);
                            canvas2.Stroke();
                        });
                    }
                })
                .OnClick(0, (_, e) =>
                {
                    if (_skipNextClick) { _skipNextClick = false; return; }
                    if (_editorCamera != null && _editorCamera.ConsumeSuppressViewportClick()) return;
                    if (_handToolActive || Input.IsAltPressed || sceneEditorConsumedInput) return;
                    // A left release during middle-button navigation is not a selection click.
                    // Scene editors are bypassed while the camera owns the pointer.
                    if (Input.GetMouseButton(2) || Input.GetMouseButtonUp(2)) return;
                    if (_transformGizmo != null && _gizmoActive && _transformGizmo.IsOver) return;
                    if (_viewManipulator != null && _viewManipulator.IsOver) return;

                    Float2 localPos = new Float2((float)e.RelativePosition.X, (float)e.RelativePosition.Y);
                    Float2 panelSize = new Float2(width, height);
                    PickObject(scene, localPos, panelSize);
                })
                .OnDragStart(e =>
                {
                    // Marquee only from empty space: not in Hand tool, not while orbiting (Alt),
                    // flying (RMB), panning (MMB), over a gizmo/ViewCube handle, or when a scene editor owns input.
                    if (_handToolActive || Input.IsAltPressed || sceneEditorConsumedInput) return;
                    if (Input.GetMouseButton(1) || Input.GetMouseButton(2)) return;
                    if (_transformGizmo != null && _gizmoActive && _transformGizmo.IsOver) return;
                    if (_viewManipulator != null && _viewManipulator.IsOver) return;
                    // Paper stores the press in window coordinates. Match OnDragging's viewport-relative position.
                    _rubberBand.Begin(e.StartPosition - e.ElementRect.Min);
                })
                .OnDragging(e =>
                {
                    if (!_rubberBand.Active || _editorCamera == null) return;
                    // Live selection can move a handle under the pointer. Only a captured drag takes precedence.
                    if (_gizmoActive && _transformGizmo?.IsDragging == true)
                    {
                        _rubberBand.Cancel();
                        return;
                    }
                    _rubberBand.Update(scene, _editorCamera.Camera,
                        new Float2((float)e.RelativePosition.X, (float)e.RelativePosition.Y),
                        new Float2(width, height), Input.IsCtrlPressed, Input.IsShiftPressed);
                    _renderSchedule.Invalidate();
                })
                .OnDragEnd(_ =>
                {
                    if (!_rubberBand.Active) return;
                    _rubberBand.EndDrag();
                    _skipNextClick = true;
                });

            // Scene view keyboard shortcuts (only when hovered, no mouse button/camera nav/gizmo drag active, and no text input/popup owns keyboard)
            bool mouseOrNavBusy = Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2)
                || (_editorCamera?.IsNavigating ?? false)
                || (_transformGizmo?.IsDragging ?? false);
            if (isHovered && !shortcutsBlocked && !ShortcutManager.IsRebinding && !mouseOrNavBusy)
            {
                if (ShortcutManager.IsPressed("Scene/Delete"))
                {
                    // Shared with HierarchyPanel so the viewport enforces the same prefab
                    // structural-child protection and grouped undo registration as the Hierarchy's Delete.
                    HierarchyPanel.DeleteGameObjects(HierarchyPanel.ExcludeNestedSelections(Selection.GetSelected<GameObject>().ToList()));
                    Selection.Clear();
                }
                else if (ShortcutManager.IsPressed("Scene/Duplicate"))
                {
                    var dupes = GameObjectClipboard.Duplicate(Selection.GetSelected<GameObject>().ToList());
                    if (dupes.Count > 0) Undo.RegisterCreatedObjectGroup(dupes, "Duplicate");
                }
                else if (ShortcutManager.IsPressed("Scene/Copy"))
                {
                    GameObjectClipboard.Copy(Selection.GetSelected<GameObject>().ToList());
                }
                else if (ShortcutManager.IsPressed("Scene/Paste"))
                {
                    var pasted = GameObjectClipboard.Paste();
                    if (pasted.Count > 0) Undo.RegisterCreatedObjectGroup(pasted, "Paste");
                }
                else if (ShortcutManager.IsPressed("Scene/AlignWithView"))
                {
                    AlignSelectionWithView();
                }
                else if (ShortcutManager.IsPressed("Scene/MoveToView"))
                {
                    MoveSelectionToView();
                }
                else if (ShortcutManager.IsPressed("Scene/Toggle2D"))
                {
                    _settings.Is2D = !_settings.Is2D;
                    _editorCamera?.Set2DMode(_settings.Is2D, _settings.ViewOrthographic);
                    InvalidateRender();
                }
                else if (ShortcutManager.IsPressed("Scene/FocusLock"))
                {
                    _followSelection = !_followSelection;
                    _hasFollowCenter = false;
                    if (_followSelection && _editorCamera != null)
                    {
                        _editorCamera.FocusSelection();
                        if (TryComputeSelectionCenter(out Float3 center))
                        {
                            _followLastTargetCenter = center;
                            _hasFollowCenter = true;
                        }
                        else
                        {
                            _followSelection = false;
                        }
                        InvalidateRender();
                    }
                }

                // Gizmo tool switching
                if (ShortcutManager.IsPressed("Scene/ToolHand"))
                    SetHandTool();
                else if (ShortcutManager.IsPressed("Scene/ToolTranslate"))
                    SetGizmoMode(Gizmo.TransformGizmoMode.Translate);
                else if (ShortcutManager.IsPressed("Scene/ToolRotate"))
                    SetGizmoMode(Gizmo.TransformGizmoMode.Rotate);
                else if (ShortcutManager.IsPressed("Scene/ToolScale"))
                    SetGizmoMode(Gizmo.TransformGizmoMode.ScaleAll);
                else if (ShortcutManager.IsPressed("Scene/ToolRect"))
                    SetRectTool();
                else if (ShortcutManager.IsPressed("Scene/ToolUniversal"))
                    SetGizmoMode(Gizmo.TransformGizmoMode.Universal);
            }

            // Accept asset drops via registry-discovered handlers (+ C# script attachment)
            if (isHovered && DragDrop.IsDraggingType<AssetDragPayload>())
            {
                var dragPayload = (AssetDragPayload)DragDrop.Payload!;
                var handler = EditorRegistries.FindSceneDropHandler(dragPayload.AssetType);
                bool isScript = handler == null && ScriptAssetDropHelper.ResolveMonoBehaviourType(dragPayload) != null;
                DragDrop.SetVisualMode(paper, handler == null && !isScript ? DragVisualMode.Rejected
                    : (dragPayload.AssetType == typeof(Material) || isScript) ? DragVisualMode.Link : DragVisualMode.Copy);

                string? hint = handler?.DropHint ?? (isScript ? $"{EditorIconBindings.CSharpScript}  Drop on object to attach script" : null);
                if (hint != null)
                {
                    paper.Box("sv_drop_indicator")
                        .PositionType(PositionType.SelfDirected)
                        .Position(0, height - 24).Size(width, 24)
                        .BackgroundColor(Color.FromArgb(150, EditorTheme.Neutral400))
                        .IsNotInteractable()
                        .Text(hint, font)
                        .TextColor(EditorTheme.Purple400)
                        .FontSize(EditorTheme.FontSizeSmall)
                        .Alignment(TextAlignment.MiddleCenter);
                }
            }

            if (isHovered && DragDrop.IsDropFrameFor(paper) && DragDrop.Payload is AssetDragPayload assetDrop)
            {
                var handler = EditorRegistries.FindSceneDropHandler(assetDrop.AssetType);
                bool isScript = handler == null && ScriptAssetDropHelper.ResolveMonoBehaviourType(assetDrop) != null;
                if (handler != null || isScript)
                {
                    // Convert Paper-space pointer to viewport-local using the cached viewport
                    // rect. CurrentParent here is an enclosing container (toolbar row etc.),
                    // so subtracting its origin put the drop off to the side of the camera.
                    Float2 mouseLocal = paper.PointerPos - new Float2(
                        (float)_viewportAbsoluteRect.Min.X, (float)_viewportAbsoluteRect.Min.Y);

                    var dropCtx = new SceneDropContext
                    {
                        Scene = scene,
                        Camera = _editorCamera!,
                        MouseLocal = mouseLocal,
                        PanelSize = new Float2(width, height),
                    };
                    if (handler != null) handler.Handle(assetDrop, dropCtx);
                    else ScriptAssetDropHelper.HandleSceneDrop(assetDrop, dropCtx);
                    DragDrop.EndDrag();
                }
            }

            // Speed indicator (shows briefly when scroll changes fly speed)
            DrawSpeedIndicator(paper, font, width, height);

            // View manipulator (orientation cube) drawn as 2D overlay on top-right
            DrawViewManipulator(paper, font, width, height);

            // Movable overlays (tools, grid & snap, camera preview) + the overlay bar
            _overlays.Draw(paper, font, width, height);
        }
    }

    /// <summary>
    /// Unity 7's SceneView camera container uses RenderHints.ClipWithScissors. Keep the rendered
    /// view and its foreground gizmos/scene-editor overlays inside the same viewport rectangle.
    /// </summary>
    internal static ElementBuilder CreateViewportElement(Paper paper, float width, float height)
        => paper.Box("sv_viewport").Size(width, height).Clip();

    internal bool HandleArrowNavigation(Paper paper, EditorCamera camera, float dt)
    {
        if (camera.IsNavigating) return false;

        int horizontal = (paper.IsKeyDown(PaperKey.Right) ? 1 : 0) - (paper.IsKeyDown(PaperKey.Left) ? 1 : 0);
        int vertical = (paper.IsKeyDown(PaperKey.Up) ? 1 : 0) - (paper.IsKeyDown(PaperKey.Down) ? 1 : 0);
        if (horizontal == 0 && vertical == 0) return false;
        if (!ShortcutManager.CanHandleArrowKeys(paper, this)
            || paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl)
            || paper.IsKeyDown(PaperKey.LeftAlt) || paper.IsKeyDown(PaperKey.RightAlt))
            return false;

        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        camera.MoveByArrowKeys(horizontal, vertical, shift, dt);
        return true;
    }

    /// <summary>
    /// True only when the pointer is over the render texture itself. Overlays are children of the
    /// same container, so <c>IsParentHovered</c> would also be true while the pointer is on an
    /// overlay slider — which would dolly the camera instead of dragging the slider.
    /// </summary>
    private bool IsViewportHovered(Paper paper)
    {
        // Keep active SceneView camera gestures alive even when cursor-lock warps the OS pointer
        // or the pointer drags outside the viewport bounds — but never react to GameView's global CursorLocked.
        if (_editorCamera != null && (_editorCamera.IsLookLocked || _editorCamera.IsNavigating))
            return true;
        // Paper's hover ID is from the previous frame. A press crossing the viewport
        // boundary belongs to the surface under the current pointer, not both panels.
        if (Input.GetMouseButtonDown(2) && _viewportElementId != 0)
        {
            bool inside = _viewportAbsoluteRect.Contains(paper.PointerPos);
            if (!inside || !_viewportAbsoluteRect.Contains(paper.PreviousPointerPos)) return inside;
        }
        if (_viewportElementId != 0 && paper.HoveredElementId == _viewportElementId)
            return true;
        if (paper.HoveredElementId != 0) return false;
        if (_viewportAbsoluteRect.Size.X <= 0f || _viewportAbsoluteRect.Size.Y <= 0f)
            return false;
        Float2 p = paper.PointerPos;
        return p.X >= (float)_viewportAbsoluteRect.Min.X && p.X < (float)_viewportAbsoluteRect.Max.X
            && p.Y >= (float)_viewportAbsoluteRect.Min.Y && p.Y < (float)_viewportAbsoluteRect.Max.Y;
    }

    private const double EditModeIdleCameraPreviewIntervalSeconds = 0.25;
    private double _lastCameraPreviewRenderTime = double.NegativeInfinity;
    private int _lastPreviewEditorPoseVersion;
    private bool _hasLastPreviewEditorPoseVersion;

    private void RenderCameraPreview() => RenderCameraPreviewCore(deferContinuousWhileNavigating: false, editIdleIntervalSeconds: 0.0);

    internal void RenderCameraPreviewCore(bool deferContinuousWhileNavigating, double editIdleIntervalSeconds = 0.0)
    {
        var overlay = _overlays.Find("cameras");
        if (overlay is not { Visible: true, Collapsed: false })
            return;

        Camera? camera = FindPreviewCamera();
        if (camera == null) return;

        // Keep the preview target at least as sharp as the original 320px-wide preview, then
        // scale it to the camera aspect and cap GPU allocation while allowing a large UI pane.
        float aspect = CameraPreviewAspect();
        float targetWidth = MathF.Max(320f, _cameraPreviewContentWidth);
        float targetHeight = targetWidth / MathF.Max(0.1f, aspect);
        float renderScale = MathF.Min(1f, CameraPreviewMaximumRenderDimension / MathF.Max(targetWidth, targetHeight));
        int previewWidth = Math.Clamp((int)MathF.Round(targetWidth * renderScale), 32, CameraPreviewMaximumRenderDimension);
        int previewHeight = Math.Clamp((int)MathF.Round(targetHeight * renderScale), 32, CameraPreviewMaximumRenderDimension);

        _cameraPreview ??= new CameraPreview();
        Scene? previewScene = camera.GameObject?.Scene;
        bool isPlaying = Runtime.Application.IsPlaying;
        bool continuous = isPlaying
            || (!deferContinuousWhileNavigating && !EditorSettings.Instance.OnDemandRendering);
        double now = Time.UnscaledTotalTime;
        // In Edit Mode with OnDemandRendering off, rendering the full scene a second time for the
        // small Camera Preview overlay on every idle frame nearly halves SceneView FPS. Any scene,
        // transform, quality, size, or camera change still renders immediately (0-frame lag via
        // _cameraPreviewSchedule); only unchanged idle continuous refreshes are rate-limited to 4 Hz
        // so async asset completion is picked up without burning GPU/CPU every frame.
        // Keep the schedule's `continuous` flag stable (false) while throttled so EditorViewportRenderSchedule
        // does not treat per-frame throttle transitions as OnDemand mode flips.
        bool useEditIdleThrottle = !isPlaying && editIdleIntervalSeconds > 0.0;
        long previewSceneVersion = previewScene != null
            ? EditorSceneManager.ChangeVersion ^ ((long)previewScene.StructureVersion << 24)
            : EditorSceneManager.ChangeVersion;
        bool previewDue = previewScene != null && _cameraPreviewSchedule.ShouldRender(
            continuous && !useEditIdleThrottle,
            previewScene,
            previewSceneVersion,
            QualitySettings.Version,
            previewWidth,
            previewHeight,
            camera.InstanceID + ((long)camera.Transform.Version << 20));
        if (!previewDue && previewScene != null && useEditIdleThrottle && continuous
            && (now - _lastCameraPreviewRenderTime) >= editIdleIntervalSeconds)
        {
            previewDue = true;
        }
        if (previewDue || _cameraPreview.LastCamera != camera || _cameraPreview.Texture == null)
        {
            _cameraPreview.Render(camera, previewWidth, previewHeight);
            _lastCameraPreviewRenderTime = now;
        }
    }

    private float CameraPreviewAspect()
    {
        if (_previewMatchGameAspect && GameViewPanel.ActiveInstance?.RenderTarget is { Height: > 0 } target)
            return target.Width / (float)target.Height;
        return 16f / 9f;
    }

    internal void ResizeCameraPreview(float deltaX, float deltaY)
    {
        var current = CameraPreviewContentSize;
        var resized = new Float2(
            float.IsFinite(deltaX) ? current.X + deltaX : current.X,
            float.IsFinite(deltaY) ? current.Y + deltaY : current.Y);
        _cameraPreviewContentWidth = Math.Clamp(resized.X,
            CameraPreviewMinimumFrameWidth - CameraPreviewFrameChromeWidth,
            CameraPreviewMaximumFrameSize - CameraPreviewFrameChromeWidth);
        _cameraPreviewContentHeight = Math.Clamp(resized.Y,
            CameraPreviewMinimumFrameHeight - CameraPreviewFrameChromeHeight,
            CameraPreviewMaximumFrameSize - CameraPreviewFrameChromeHeight);
        if (_overlays.Find("cameras") is { } overlay)
            overlay.Width = CameraPreviewFrameSize.X;
    }

    internal static bool HitRenderable(GameObject go, Ray ray, out float distance)
    {
        var meshRenderer = go.GetComponent<MeshRenderer>();
        if (meshRenderer != null && meshRenderer.EnabledInHierarchy && meshRenderer.Raycast(ray, out distance))
            return true;

        var skinned = go.GetComponent<SkinnedMeshRenderer>();
        if (skinned != null && skinned.EnabledInHierarchy && skinned.SharedMesh.Res != null)
        {
            AABB worldBounds = skinned.SharedMesh.Res.bounds.TransformBy(go.Transform.LocalToWorldMatrix);
            if (RayIntersectsAabb(ray, worldBounds, out distance))
                return true;
        }

        if (go.GetComponent<SpriteRenderer>() is { EnabledInHierarchy: true } sprite
            && SceneView.Editors.SpriteSceneEditor.Raycast(sprite, ray, out distance))
            return true;

        distance = float.MaxValue;
        return false;
    }

    internal static bool RayIntersectsAabb(Ray ray, AABB bounds, out float distance)
    {
        float tMin = 0f;
        float tMax = float.MaxValue;

        if (!SlabIntersect(ray.Origin.X, ray.Direction.X, bounds.Min.X, bounds.Max.X, ref tMin, ref tMax)
            || !SlabIntersect(ray.Origin.Y, ray.Direction.Y, bounds.Min.Y, bounds.Max.Y, ref tMin, ref tMax)
            || !SlabIntersect(ray.Origin.Z, ray.Direction.Z, bounds.Min.Z, bounds.Max.Z, ref tMin, ref tMax))
        {
            distance = float.MaxValue;
            return false;
        }

        distance = tMin >= 0f ? tMin : 0f;
        return true;

        static bool SlabIntersect(float origin, float dir, float min, float max, ref float tMin, ref float tMax)
        {
            if (MathF.Abs(dir) < 1e-8f)
                return origin >= min && origin <= max;
            float inv = 1f / dir;
            float t1 = (min - origin) * inv;
            float t2 = (max - origin) * inv;
            if (t1 > t2) (t1, t2) = (t2, t1);
            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            return tMin <= tMax;
        }
    }

    internal static GameObject? PickObjectAt(Scene scene, EditorCamera camera, Float2 screenPos, Float2 panelSize)
    {
        var ray = camera.ScreenPointToRay(screenPos, panelSize);

        GameObject? bestHit = null;
        float bestDist = float.MaxValue;

        var scenes = CollectPickableScenes(scene);
        for (int s = 0; s < scenes.Count; s++)
        {
            foreach (var go in scenes[s].ActiveObjects)
            {
                if (go.HideFlags.HasFlag(HideFlags.Hide)) continue;
                if (!SceneVisibilityManager.IsPickingEnabledInHierarchy(go)) continue;

                if (HitRenderable(go, ray, out float dist) && dist < bestDist)
                {
                    bestDist = dist;
                    bestHit = go;
                }
            }
        }

        // UI elements aren't visible to MeshRenderer raycasts but should still be selectable from the
        // scene view. The scene view lays UI out in world space (ReferenceResolution + transform), so
        // pick with the same world-space override or the design-space hit test would disagree with
        // what's drawn.
        bool prevWorldSpace = GameCanvas.EditorWorldSpaceOverride;
        GameCanvas.EditorWorldSpaceOverride = true;
        try
        {
            for (int s = 0; s < scenes.Count; s++)
            {
                GameObject? uiHit = UIPicker.Pick(scenes[s], ray);
                if (uiHit != null && SceneVisibilityManager.IsPickingEnabledInHierarchy(uiHit))
                    return uiHit;
            }
        }
        finally
        {
            GameCanvas.EditorWorldSpaceOverride = prevWorldSpace;
        }

        return bestHit;
    }

    private static List<Scene> CollectPickableScenes(Scene primary)
    {
        var scenes = new List<Scene>(4);
        if (!PrefabEditingMode.IsEditing && Runtime.SceneManagement.SceneManager.SceneCount > 1)
        {
            for (int s = 0; s < Runtime.SceneManagement.SceneManager.SceneCount; s++)
            {
                Scene loaded = Runtime.SceneManagement.SceneManager.GetSceneAt(s);
                if (!loaded.IsDisposed && loaded.IsLoaded) scenes.Add(loaded);
            }
            if (Runtime.SceneManagement.SceneManager.GetDontDestroyOnLoadScene() is { IsDisposed: false } ddol)
                scenes.Add(ddol);
        }
        if (scenes.Count == 0 && !primary.IsDisposed)
            scenes.Add(primary);
        return scenes;
    }

    private void PickObject(Scene scene, Float2 screenPos, Float2 panelSize)
    {
        _pickHits.Clear();
        CollectHits(scene, _editorCamera!, screenPos, panelSize, _pickHits);

        bool samePoint = MathF.Abs(screenPos.X - _lastPickPos.X) < 4f
                      && MathF.Abs(screenPos.Y - _lastPickPos.Y) < 4f;
        _lastPickPos = screenPos;

        if (_pickHits.Count == 0)
        {
            if (!Input.IsCtrlPressed && !Input.IsShiftPressed)
                Selection.Clear();
            return;
        }

        // Unity's click-through: clicking the same spot again steps to the hit behind the
        // currently selected one, wrapping around.
        int index = 0;
        if (samePoint && _pickHits.Count > 1)
        {
            for (int i = 0; i < _pickHits.Count; i++)
            {
                if (Selection.IsSelected(_pickHits[i].go))
                {
                    index = (i + 1) % _pickHits.Count;
                    break;
                }
            }
        }

        var bestHit = _pickHits[index].go;
        if (Input.IsCtrlPressed)
            Selection.ToggleSelection(bestHit);
        else
            Selection.Select(bestHit);

        // Ping so the Hierarchy scrolls to and briefly highlights the clicked GO.
        Selection.Ping(bestHit.Identifier);
    }

    /// <summary>All pickable hits under a screen point, nearest first (UI hits lead, matching
    /// <see cref="PickObjectAt"/>'s priority). Fills the caller's buffer — no allocation.</summary>
    private static void CollectHits(Scene scene, EditorCamera camera, Float2 screenPos, Float2 panelSize,
        List<(GameObject go, float dist)> hits)
    {
        var ray = camera.ScreenPointToRay(screenPos, panelSize);
        var scenes = CollectPickableScenes(scene);

        for (int s = 0; s < scenes.Count; s++)
        {
            foreach (var go in scenes[s].ActiveObjects)
            {
                if (go.HideFlags.HasFlag(HideFlags.Hide)) continue;
                if (!SceneVisibilityManager.IsPickingEnabledInHierarchy(go)) continue;

                if (HitRenderable(go, ray, out float dist))
                    hits.Add((go, dist));
            }
        }
        hits.Sort(static (a, b) => a.dist.CompareTo(b.dist));

        // UI wins over mesh hits, same as single-pick (see PickObjectAt).
        bool prevWorldSpace = GameCanvas.EditorWorldSpaceOverride;
        GameCanvas.EditorWorldSpaceOverride = true;
        try
        {
            for (int s = 0; s < scenes.Count; s++)
            {
                GameObject? uiHit = UIPicker.Pick(scenes[s], ray);
                if (uiHit != null && SceneVisibilityManager.IsPickingEnabledInHierarchy(uiHit))
                {
                    hits.Insert(0, (uiHit, 0f));
                    break;
                }
            }
        }
        finally
        {
            GameCanvas.EditorWorldSpaceOverride = prevWorldSpace;
        }
    }

    /// <summary>Ctrl+Shift+F: move every selected object to the editor camera's position and
    /// orientation (Unity's Align With View), as a single undo step.</summary>
    private static bool TryComputeSelectionCenter(out Float3 center)
    {
        Float3 sum = Float3.Zero;
        int count = 0;
        foreach (var go in Selection.GetSelected<GameObject>())
        {
            sum += go.Transform.Position;
            count++;
        }
        if (count == 0)
        {
            center = Float3.Zero;
            return false;
        }
        center = sum / count;
        return true;
    }

    private void MoveSelectionToView()
    {
        var cam = _editorCamera;
        if (cam == null) return;
        Float3 targetPos = cam.Pivot;

        var snapshots = new List<(Guid id, Float3 pos)>();
        foreach (var go in Selection.GetSelected<GameObject>())
            snapshots.Add((go.Identifier, go.Transform.Position));
        if (snapshots.Count == 0) return;

        Undo.RegisterAction("Move To View",
            undo: () =>
            {
                foreach (var (id, pos) in snapshots)
                {
                    var g = Undo.FindGO(id);
                    if (g != null) g.Transform.Position = pos;
                }
            },
            redo: () =>
            {
                foreach (var (id, _) in snapshots)
                {
                    var g = Undo.FindGO(id);
                    if (g != null) g.Transform.Position = targetPos;
                }
            });

        foreach (var go in Selection.GetSelected<GameObject>())
            go.Transform.Position = targetPos;
        EditorSceneManager.MarkDirty();
        _renderSchedule.Invalidate();
    }

    private void AlignSelectionWithView()
    {
        var cam = _editorCamera;
        if (cam == null) return;
        var targetRot = cam.Camera.GameObject.Transform.Rotation;
        var targetPos = cam.Position;

        var snapshots = new List<(Guid id, Float3 pos, Quaternion rot)>();
        foreach (var go in Selection.GetSelected<GameObject>())
            snapshots.Add((go.Identifier, go.Transform.Position, go.Transform.Rotation));
        if (snapshots.Count == 0) return;

        Undo.RegisterAction("Align With View",
            undo: () =>
            {
                foreach (var (id, pos, rot) in snapshots)
                {
                    var g = Undo.FindGO(id);
                    if (g == null) continue;
                    g.Transform.Position = pos;
                    g.Transform.Rotation = rot;
                }
            },
            redo: () =>
            {
                foreach (var (id, _, _) in snapshots)
                {
                    var g = Undo.FindGO(id);
                    if (g == null) continue;
                    g.Transform.Position = targetPos;
                    g.Transform.Rotation = targetRot;
                }
            });

        foreach (var go in Selection.GetSelected<GameObject>())
        {
            go.Transform.Position = targetPos;
            go.Transform.Rotation = targetRot;
        }
        EditorSceneManager.MarkDirty();
        _renderSchedule.Invalidate();
    }

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        if (_editorCamera == null) return false;
        var p = _editorCamera.Position;
        state["px"] = p.X; state["py"] = p.Y; state["pz"] = p.Z;
        state["yaw"] = _editorCamera.Yaw;
        state["pitch"] = _editorCamera.Pitch;
        state["cameraPreviewContentWidth"] = _cameraPreviewContentWidth;
        state["cameraPreviewContentHeight"] = _cameraPreviewContentHeight;
        state["cameraPreviewFrameWidth"] = CameraPreviewFrameSize.X;
        state["cameraPreviewFrameHeight"] = CameraPreviewFrameSize.Y;
        state["grid"] = _settings.ShowGrid;
        state["gizmos"] = _settings.ShowGizmos;
        state["gridSize"] = _settings.GridSize;
        state["gridSizeX"] = _settings.GridSizes.X;
        state["gridSizeY"] = _settings.GridSizes.Y;
        state["gridSizeZ"] = _settings.GridSizes.Z;
        state["gridSizeLinked"] = _settings.GridSizeLinked;
        state["gridPlane"] = (int)_settings.GridPlane;
        state["gridOpacity"] = _settings.GridOpacity;
        state["gridClosestToHandle"] = _settings.ShowClosestGridToHandle;
        state["gridPositionX"] = _settings.GridPosition.X;
        state["gridPositionY"] = _settings.GridPosition.Y;
        state["gridPositionZ"] = _settings.GridPosition.Z;
        state["gridRotationX"] = _settings.GridRotation.X;
        state["gridRotationY"] = _settings.GridRotation.Y;
        state["gridRotationZ"] = _settings.GridRotation.Z;
        state["gridLastPositionX"] = _settings.LastCustomGridPosition.X;
        state["gridLastPositionY"] = _settings.LastCustomGridPosition.Y;
        state["gridLastPositionZ"] = _settings.LastCustomGridPosition.Z;
        state["gridLastRotationX"] = _settings.LastCustomGridRotation.X;
        state["gridLastRotationY"] = _settings.LastCustomGridRotation.Y;
        state["gridLastRotationZ"] = _settings.LastCustomGridRotation.Z;
        state["pivot"] = (int)_settings.Pivot;
        state["handleOrientation"] = (int)_settings.Orientation;
        state["snap"] = _settings.SnapEnabled;
        state["snapMoveEnabled"] = _settings.MoveSnapEnabled;
        state["snapAngleEnabled"] = _settings.AngleSnapEnabled;
        state["snapScaleEnabled"] = _settings.ScaleSnapEnabled;
        state["snapMove"] = _settings.MoveSnap;
        state["snapMoveX"] = _settings.MoveSnapSizes.X;
        state["snapMoveY"] = _settings.MoveSnapSizes.Y;
        state["snapMoveZ"] = _settings.MoveSnapSizes.Z;
        state["snapMoveLinked"] = _settings.MoveSnapLinked;
        state["snapRotate"] = _settings.RotateSnap;
        state["snapScale"] = _settings.ScaleSnap;
        state["drawMode"] = (int)_settings.DrawMode;
        state["sceneLighting"] = _settings.SceneLightingEnabled;
        state["lastDebugDrawMode"] = (int)_settings.LastDebugDrawMode;
        state["is2D"] = _settings.Is2D;
        state["viewOrtho"] = _settings.ViewOrthographic;
        state["showBackground"] = _settings.ShowBackground;
        state["audio"] = _settings.AudioEnabled;
        state["fx"] = _settings.EffectsEnabled;
        state["alwaysRefresh"] = _settings.AlwaysRefresh;
        state["outline"] = GizmoSettings.SelectionOutline;
        state["selectionWire"] = GizmoSettings.SelectionWire;
        state["icons3d"] = GizmoSettings.Show3DIcons;
        state["iconScale"] = GizmoSettings.IconScale;
        state["gizmoScale"] = GizmoSettings.GizmoScale;
        state["fadeGizmos"] = GizmoSettings.FadeGizmos;
        state["fadeSize"] = GizmoSettings.FadeSize;

        var hidden = new System.Text.Json.Nodes.JsonArray();
        foreach (string name in GizmoSettings.HiddenTypeNames())
            hidden.Add(name);
        state["gizmosHidden"] = hidden;

        var hiddenIcons = new System.Text.Json.Nodes.JsonArray();
        foreach (string name in GizmoSettings.HiddenIconTypeNames())
            hiddenIcons.Add(name);
        state["gizmoIconsHidden"] = hiddenIcons;

        state["overlays"] = _overlays.Serialize();
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        float px = state["px"]?.GetValue<float>() ?? 0f;
        float py = state["py"]?.GetValue<float>() ?? 5f;
        float pz = state["pz"]?.GetValue<float>() ?? -15f;
        _pendingPos = new Float3(px, py, pz);
        _pendingYaw = state["yaw"]?.GetValue<float>() ?? 0f;
        _pendingPitch = state["pitch"]?.GetValue<float>() ?? 15f;
        _hasPendingPose = true;

        float frameWidth = ReadFiniteFloat(state, "cameraPreviewFrameWidth",
            CameraPreviewMinimumFrameWidth);
        float frameHeight = ReadFiniteFloat(state, "cameraPreviewFrameHeight",
            CameraPreviewMinimumFrameHeight);
        float contentWidth = ReadFiniteFloat(state, "cameraPreviewContentWidth",
            frameWidth - CameraPreviewFrameChromeWidth);
        float contentHeight = ReadFiniteFloat(state, "cameraPreviewContentHeight",
            frameHeight - CameraPreviewFrameChromeHeight);
        _cameraPreviewContentWidth = Math.Clamp(contentWidth,
            CameraPreviewMinimumFrameWidth - CameraPreviewFrameChromeWidth,
            CameraPreviewMaximumFrameSize - CameraPreviewFrameChromeWidth);
        _cameraPreviewContentHeight = Math.Clamp(contentHeight,
            CameraPreviewMinimumFrameHeight - CameraPreviewFrameChromeHeight,
            CameraPreviewMaximumFrameSize - CameraPreviewFrameChromeHeight);

        _settings.ShowGrid = state["grid"]?.GetValue<bool>() ?? _settings.ShowGrid;
        _settings.ShowGizmos = state["gizmos"]?.GetValue<bool>() ?? _settings.ShowGizmos;
        _settings.GridSize = state["gridSize"]?.GetValue<float>() ?? _settings.GridSize;
        if (state["gridSizeX"] is not null || state["gridSizeY"] is not null || state["gridSizeZ"] is not null)
        {
            _settings.GridSizes = new Float3(
                state["gridSizeX"]?.GetValue<float>() ?? _settings.GridSizes.X,
                state["gridSizeY"]?.GetValue<float>() ?? _settings.GridSizes.Y,
                state["gridSizeZ"]?.GetValue<float>() ?? _settings.GridSizes.Z);
            _settings.RestoreGridSizeLink(state["gridSizeLinked"]?.GetValue<bool>() ?? _settings.GridSizeLinked);
        }
        if (state["gridPlane"]?.GetValue<int>() is int gridPlane && gridPlane is >= 0 and <= 2)
            _settings.GridPlane = (EditorGridAxis)gridPlane;
        if (state["gridOpacity"]?.GetValue<float>() is float gridOpacity)
            _settings.SetGridOpacity(gridOpacity);
        _settings.ShowClosestGridToHandle = state["gridClosestToHandle"]?.GetValue<bool>() ?? _settings.ShowClosestGridToHandle;
        if (state["gridPositionX"] is not null || state["gridPositionY"] is not null || state["gridPositionZ"] is not null
            || state["gridRotationX"] is not null || state["gridRotationY"] is not null || state["gridRotationZ"] is not null
            || state["gridLastPositionX"] is not null || state["gridLastPositionY"] is not null || state["gridLastPositionZ"] is not null
            || state["gridLastRotationX"] is not null || state["gridLastRotationY"] is not null || state["gridLastRotationZ"] is not null)
        {
            _settings.RestoreGridTransform(
                new Float3(state["gridPositionX"]?.GetValue<float>() ?? _settings.GridPosition.X,
                    state["gridPositionY"]?.GetValue<float>() ?? _settings.GridPosition.Y,
                    state["gridPositionZ"]?.GetValue<float>() ?? _settings.GridPosition.Z),
                new Float3(state["gridRotationX"]?.GetValue<float>() ?? _settings.GridRotation.X,
                    state["gridRotationY"]?.GetValue<float>() ?? _settings.GridRotation.Y,
                    state["gridRotationZ"]?.GetValue<float>() ?? _settings.GridRotation.Z),
                new Float3(state["gridLastPositionX"]?.GetValue<float>() ?? _settings.LastCustomGridPosition.X,
                    state["gridLastPositionY"]?.GetValue<float>() ?? _settings.LastCustomGridPosition.Y,
                    state["gridLastPositionZ"]?.GetValue<float>() ?? _settings.LastCustomGridPosition.Z),
                new Float3(state["gridLastRotationX"]?.GetValue<float>() ?? _settings.LastCustomGridRotation.X,
                    state["gridLastRotationY"]?.GetValue<float>() ?? _settings.LastCustomGridRotation.Y,
                    state["gridLastRotationZ"]?.GetValue<float>() ?? _settings.LastCustomGridRotation.Z));
        }
        if (state["pivot"]?.GetValue<int>() is int pivot && pivot is 0 or 1)
            _settings.Pivot = (PivotMode)pivot;
        if (state["handleOrientation"]?.GetValue<int>() is int orientation && orientation is 0 or 1)
            _settings.Orientation = (HandleOrientation)orientation;
        _settings.MoveSnapEnabled = state["snapMoveEnabled"]?.GetValue<bool>() ?? state["snap"]?.GetValue<bool>() ?? _settings.MoveSnapEnabled;
        _settings.AngleSnapEnabled = state["snapAngleEnabled"]?.GetValue<bool>() ?? state["snap"]?.GetValue<bool>() ?? _settings.AngleSnapEnabled;
        _settings.ScaleSnapEnabled = state["snapScaleEnabled"]?.GetValue<bool>() ?? state["snap"]?.GetValue<bool>() ?? _settings.ScaleSnapEnabled;
        _settings.MoveSnap = state["snapMove"]?.GetValue<float>() ?? _settings.MoveSnap;
        if (state["snapMoveX"] is not null || state["snapMoveY"] is not null || state["snapMoveZ"] is not null)
        {
            _settings.MoveSnapSizes = new Float3(
                state["snapMoveX"]?.GetValue<float>() ?? _settings.MoveSnapSizes.X,
                state["snapMoveY"]?.GetValue<float>() ?? _settings.MoveSnapSizes.Y,
                state["snapMoveZ"]?.GetValue<float>() ?? _settings.MoveSnapSizes.Z);
            _settings.RestoreMoveSnapLink(state["snapMoveLinked"]?.GetValue<bool>() ?? _settings.MoveSnapLinked);
        }
        _settings.RotateSnap = state["snapRotate"]?.GetValue<float>() ?? _settings.RotateSnap;
        _settings.ScaleSnap = state["snapScale"]?.GetValue<float>() ?? _settings.ScaleSnap;
        if (state["drawMode"]?.GetValue<int>() is int drawMode && drawMode is >= 0 and <= 4)
            _settings.DrawMode = (Runtime.Rendering.DebugViewMode)drawMode;
        _settings.SceneLightingEnabled = state["sceneLighting"]?.GetValue<bool>() ?? _settings.SceneLightingEnabled;
        if (state["lastDebugDrawMode"]?.GetValue<int>() is int lastDebugMode)
            _settings.RestoreLastDebugMode((Runtime.Rendering.DebugViewMode)lastDebugMode);
        _settings.Is2D = state["is2D"]?.GetValue<bool>() ?? _settings.Is2D;
        _settings.ViewOrthographic = state["viewOrtho"]?.GetValue<bool>() ?? _settings.ViewOrthographic;
        _settings.ShowBackground = state["showBackground"]?.GetValue<bool>() ?? _settings.ShowBackground;
        _settings.AudioEnabled = state["audio"]?.GetValue<bool>() ?? _settings.AudioEnabled;
        _settings.EffectsEnabled = state["fx"]?.GetValue<bool>() ?? _settings.EffectsEnabled;
        _settings.AlwaysRefresh = state["alwaysRefresh"]?.GetValue<bool>() ?? _settings.AlwaysRefresh;
        GizmoSettings.SelectionOutline = state["outline"]?.GetValue<bool>() ?? GizmoSettings.SelectionOutline;
        // Pre-split layouts only stored "outline" for both; fall back to it so an upgrade keeps the
        // wire box the user already had rather than silently dropping it.
        GizmoSettings.SelectionWire = state["selectionWire"]?.GetValue<bool>()
            ?? state["outline"]?.GetValue<bool>() ?? GizmoSettings.SelectionWire;
        GizmoSettings.Show3DIcons = state["icons3d"]?.GetValue<bool>() ?? GizmoSettings.Show3DIcons;
        GizmoSettings.IconScale = state["iconScale"]?.GetValue<float>() ?? GizmoSettings.IconScale;
        GizmoSettings.GizmoScale = state["gizmoScale"]?.GetValue<float>() ?? GizmoSettings.GizmoScale;
        GizmoSettings.FadeGizmos = state["fadeGizmos"]?.GetValue<bool>() ?? GizmoSettings.FadeGizmos;
        GizmoSettings.FadeSize = state["fadeSize"]?.GetValue<float>() ?? GizmoSettings.FadeSize;

        if (state["gizmosHidden"] is System.Text.Json.Nodes.JsonArray hidden)
        {
            var names = new System.Collections.Generic.List<string>();
            foreach (var node in hidden)
                if (node?.GetValue<string>() is string name) names.Add(name);
            GizmoSettings.RestoreHiddenTypeNames(names);
        }

        if (state["gizmoIconsHidden"] is System.Text.Json.Nodes.JsonArray hiddenIcons)
        {
            var names = new System.Collections.Generic.List<string>();
            foreach (var node in hiddenIcons)
                if (node?.GetValue<string>() is string name) names.Add(name);
            GizmoSettings.RestoreHiddenIconTypeNames(names);
        }

        // Overlay placement needs the overlay list, which is built on the first OnGUI.
        BuildOverlays();
        var overlayState = state["overlays"] as System.Text.Json.Nodes.JsonArray;
        _overlays.Restore(overlayState);
        // Older layouts put the Tools header exactly where the new Tool Settings group starts.
        // Migrate only that old default, preserving explicit layouts saved with the new group.
        bool hasToolSettings = false;
        if (overlayState != null)
            foreach (var entry in overlayState)
                if (entry is System.Text.Json.Nodes.JsonObject overlay &&
                    overlay["id"]?.GetValue<string>() == "tool-settings")
                    hasToolSettings = true;
        if (!hasToolSettings && _overlays.Find("tools") is { Corner: OverlayCorner.TopLeft } tools &&
            tools.Offset.X == 12f && tools.Offset.Y == 12f)
            tools.Offset = new Float2(12, 48);
        if (_overlays.Find("cameras") is { } cameras)
            cameras.Width = CameraPreviewFrameSize.X;
    }

    private static float ReadFiniteFloat(System.Text.Json.Nodes.JsonObject state, string key, float fallback)
    {
        if (state[key] is not System.Text.Json.Nodes.JsonValue value)
            return fallback;
        if (value.TryGetValue<float>(out float single) && float.IsFinite(single))
            return single;
        if (value.TryGetValue<double>(out double number) && double.IsFinite(number)
            && number >= float.MinValue && number <= float.MaxValue)
            return (float)number;
        if (value.TryGetValue<int>(out int integer))
            return integer;
        return fallback;
    }

    /// <summary>
    /// Create an empty scene (camera, light, global volume) and load it.
    /// </summary>
    public static void CreateAndLoadDefaultScene()
    {
        Guid volumeGuid = Guid.Empty;
        if (EditorAssetBackend.Instance != null)
            volumeGuid = EditorAssetBackend.Instance.PathToGuid(StandardProjectTemplate.VolumeProfilePath);

        Scene scene = StandardProjectTemplate.CreateEmptyScene(volumeGuid, "Untitled Scene");
        Scene.Load(scene);
        Undo.Clear();
        Runtime.Debug.Log("Created default scene.");
    }

    /// <summary>
    /// Raycast into the scene to find a drop position. Falls back to the XZ plane at Y=0.
    /// </summary>
    internal static Float3 GetDropPosition(Scene scene, EditorCamera camera, Float2 screenPos, Float2 panelSize)
    {
        var ray = camera.ScreenPointToRay(screenPos, panelSize);

        // Try raycasting against scene objects first
        float bestDist = float.MaxValue;
        Float3 bestPos = Float3.Zero;
        bool hit = false;

        foreach (var go in scene.ActiveObjects)
        {
            if (go.HideFlags.HasFlag(HideFlags.Hide)) continue;

            if (HitRenderable(go, ray, out float dist) && dist < bestDist)
            {
                bestDist = dist;
                bestPos = ray.Origin + ray.Direction * dist;
                hit = true;
            }

        }

        if (hit) return bestPos;

        // Fallback: intersect with XZ plane at Y=0
        if (MathF.Abs(ray.Direction.Y) > 0.0001f)
        {
            float t = -ray.Origin.Y / ray.Direction.Y;
            if (t > 0)
                return ray.Origin + ray.Direction * t;
        }

        // Last resort: place 10 units in front of camera
        return ray.Origin + ray.Direction * 10f;
    }

    private readonly List<GameObject> _outlineTargets = new();
    private long _cachedOutlineSelectionVersion = -1;
    private long _cachedOutlineSceneStructureVersion = -1;
    private bool _cachedOutlineEnabled;

    /// <summary>
    /// Give "Fade Gizmos" this view's pixel metric, so a gizmo's screen size can be judged in the
    /// view gizmos exist for. Gizmos are recorded once at the top of the editor frame, before any
    /// panel draws, so the reference published here is consumed by the *next* frame's recording —
    /// a lag of one frame on a fade ramp, which is not observable.
    /// </summary>
    private void PublishGizmoFadeReference(uint rtHeight)
    {
        if (_editorCamera == null || rtHeight == 0) return;

        Camera cam = _editorCamera.Camera;
        if (_editorCamera.IsOrthographic)
        {
            // OrthographicSize is the full vertical extent (Camera.GetProjectionMatrix).
            float orthoSize = MathF.Max(0.0001f, cam.OrthographicSize);
            GizmoSettings.SetFadeReference(_editorCamera.Position, orthographic: true, rtHeight / orthoSize);
        }
        else
        {
            float halfFov = MathF.Max(0.0001f, cam.FieldOfView * 0.5f * (MathF.PI / 180f));
            GizmoSettings.SetFadeReference(_editorCamera.Position, orthographic: false,
                rtHeight / (2f * MathF.Tan(halfFov)));
        }
    }

    /// <summary>
    /// ★ M7 — Hands the current selection to the pipeline so it can draw the screen-space outline.
    /// Cached by <see cref="Selection.ChangeVersion"/>, <see cref="GizmoSettings.SelectionOutline"/>,
    /// and <see cref="Scene.StructureVersion"/> so camera-orbit frames do zero rebuild work.
    /// </summary>
    private void PublishSelectionOutlineTargets(Scene scene)
    {
        if (_editorCamera == null) return;
        long selVer = Selection.ChangeVersion;
        long structVer = scene.StructureVersion;
        bool outlineEnabled = _settings.ShowGizmos && GizmoSettings.SelectionOutline;
        if (_cachedOutlineSelectionVersion != selVer
            || _cachedOutlineSceneStructureVersion != structVer
            || _cachedOutlineEnabled != outlineEnabled)
        {
            _cachedOutlineSelectionVersion = selVer;
            _cachedOutlineSceneStructureVersion = structVer;
            _cachedOutlineEnabled = outlineEnabled;
            _outlineTargets.Clear();
            if (outlineEnabled)
            {
                var selected = Selection.Selected;
                for (int i = 0; i < selected.Count; i++)
                {
                    if (selected[i] is GameObject go && !go.IsDisposed)
                        _outlineTargets.Add(go);
                }
            }
        }
        _editorCamera.SelectionOutlineTargets = _outlineTargets;
    }

    private void DrawSelectionGizmos()
    {
        if (!_settings.ShowGizmos || !GizmoSettings.SelectionWire) return;

        foreach (var obj in Selection.Selected)
        {
            if (obj is not GameObject go) continue;

            var col = new Vector.Color(0.3f, 0.6f, 1f, 1f);

            // Collect world-space AABB from all renderers in this GO and its children
            Float3 min = new(float.MaxValue), max = new(float.MinValue);
            bool found = false;
            CollectRendererBounds(go, ref min, ref max, ref found);

            if (found)
            {
                Float3 center = (min + max) * 0.5f;
                Float3 halfExtents = (max - min) * 0.5f;
                Debug.DrawWireCube(center, halfExtents, col);
            }
            else if (go.RectTransform == null || go.GetComponentInParent<GameCanvas>(includeSelf: true) == null)
            {
                Float3 pos = go.Transform.Position;
                float s = 0.3f;
                Debug.DrawLine(pos - Float3.UnitX * s, pos + Float3.UnitX * s, col);
                Debug.DrawLine(pos - Float3.UnitY * s, pos + Float3.UnitY * s, col);
                Debug.DrawLine(pos - Float3.UnitZ * s, pos + Float3.UnitZ * s, col);
            }
        }
    }

    private static void CollectRendererBounds(GameObject go, ref Float3 min, ref Float3 max, ref bool found)
    {
        // Check MeshRenderer
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null && mr.Mesh.Res != null)
            ExpandBounds(mr.Mesh.Res.bounds, go.Transform.LocalToWorldMatrix, ref min, ref max, ref found);

        // Check SkinnedMeshRenderer
        var smr = go.GetComponent<SkinnedMeshRenderer>();
        if (smr != null && smr.SharedMesh.Res != null)
            ExpandBounds(smr.SharedMesh.Res.bounds, go.Transform.LocalToWorldMatrix, ref min, ref max, ref found);

        // Recurse into children
        foreach (var child in go.Children)
            CollectRendererBounds(child, ref min, ref max, ref found);
    }

    private static void ExpandBounds(AABB localBounds, Float4x4 matrix, ref Float3 min, ref Float3 max, ref bool found)
    {
        // Transform all 8 corners to world space and expand the combined AABB
        for (int i = 0; i < 8; i++)
        {
            Float3 corner = Float4x4.TransformPoint(new Float3(
                (i & 1) == 0 ? localBounds.Min.X : localBounds.Max.X,
                (i & 2) == 0 ? localBounds.Min.Y : localBounds.Max.Y,
                (i & 4) == 0 ? localBounds.Min.Z : localBounds.Max.Z), matrix);
            min = new Float3(MathF.Min(min.X, corner.X), MathF.Min(min.Y, corner.Y), MathF.Min(min.Z, corner.Z));
            max = new Float3(MathF.Max(max.X, corner.X), MathF.Max(max.Y, corner.Y), MathF.Max(max.Z, corner.Z));
        }
        found = true;
    }

    // ================================================================
    //  Transform Gizmo
    // ================================================================

    private void SetHandTool()
    {
        if (ActiveSceneViewEditor is ColliderSceneEditor or Joint2DSceneEditor or SpriteSkinSceneEditor) DeactivateSceneViewEditor();
        StopTransformDrag();
        _rectToolActive = false;
        _handToolActive = true;
        _gizmoActive = false;
        _renderSchedule.Invalidate();
    }

    private void SetGizmoMode(Gizmo.TransformGizmoMode mode)
    {
        if (ActiveSceneViewEditor is ColliderSceneEditor or Joint2DSceneEditor or SpriteSkinSceneEditor) DeactivateSceneViewEditor();
        StopTransformDrag();
        _handToolActive = false;
        _rectToolActive = false;
        _gizmoMode = mode;
        _transformGizmo?.SetMode(mode);
        _renderSchedule.Invalidate();
    }

    private void SetRectTool()
    {
        if (ActiveSceneViewEditor is ColliderSceneEditor or Joint2DSceneEditor or SpriteSkinSceneEditor) DeactivateSceneViewEditor();
        StopTransformDrag();
        _handToolActive = false;
        _rectToolActive = true;
        _renderSchedule.Invalidate();
    }

    private bool UpdateTransformGizmo(Paper paper, Scene scene, float width, float height)
    {
        _gizmoActive = false;
        if (_editorCamera == null) { StopTransformDrag(); return false; }
        ValidateTransformSelection();

        // Keep the displayed transform subject in sync with nearest-grid handle mode.
        if (!TryGetTransformGizmoPivot(out var activeGO, out Float3 center))
        { StopTransformDrag(); return false; }

        _gizmoActive = true;

        // Create gizmo if needed
        _transformGizmo ??= new Gizmo.TransformGizmo(_gizmoMode);

        // Handles align to the active object in Local mode and to the world axes in Global mode.
        Quaternion rotation = _settings.Orientation == HandleOrientation.Local
            ? activeGO.Transform.Rotation
            : Quaternion.Identity;
        Float3 scale = activeGO.Transform.LossyScale;
        _transformGizmo.Orientation = _settings.Orientation == HandleOrientation.Local
            ? Gizmo.TransformGizmo.GizmoOrientation.Local
            : Gizmo.TransformGizmo.GizmoOrientation.Global;

        // Update gizmo use absolute screen rect so coordinates match DrawForeground
        var cam = _editorCamera.Camera;
        var camGo = cam.GameObject;

        _transformGizmo.UpdateCamera(_viewportAbsoluteRect, cam.ViewMatrix, cam.ProjectionMatrix,
            camGo.Transform.Up, camGo.Transform.Forward, camGo.Transform.Right, camGo.Transform.Position);
        _transformGizmo.SetTransform(center, rotation, scale);

        // Mouse in Paper-logical space, matching _viewportAbsoluteRect (also Paper-logical).
        Float2 mouseAbs = paper.PointerPos;
        Float2 mouseLocal = mouseAbs - new Float2((float)_viewportAbsoluteRect.Min.X, (float)_viewportAbsoluteRect.Min.Y);
        var ray = _editorCamera.ScreenPointToRay(mouseLocal, new Float2(width, height));

        // Alt is the camera orbit modifier, so the gizmo must not capture the mouse while it is held.
        // Otherwise Alt+LMB drags the selected object instead of orbiting the view.
        bool cameraNav = Input.IsAltPressed;
        bool blockPicking = Input.GetMouseButton(1) || Input.GetMouseButton(2) || cameraNav; // Don't pick while camera moving

        // Input state for the gizmo (Origami gizmo has no Runtime dependency). Ctrl still snaps on
        // demand even when the toolbar's snap toggle is off.
        _settings.ConfigureSnapping(_transformGizmo,
            Input.GetKey(KeyCode.ControlLeft) || Input.GetKey(KeyCode.ControlRight));
        _transformGizmo.IsShiftDown = Input.GetKey(KeyCode.ShiftLeft) || Input.GetKey(KeyCode.ShiftRight);
        _transformGizmo.IsMouseDown = Input.GetMouseButtonDown(0) && !cameraNav;
        _transformGizmo.IsMouseUp = Input.GetMouseButtonUp(0);
        _transformGizmo.IsMouseHeld = Input.GetMouseButton(0) && !cameraNav;

        var result = _transformGizmo.Update(ray, mouseAbs, blockPicking);

        // Gizmo drawing happens in the viewport's DrawForeground callback (needs canvas)

        // Continuous undo: track gizmo drag start/end
        UpdateTransformDragLifetime(_transformGizmo.IsDragging);

        if (result.HasValue)
        {
            var r = result.Value;

            // Apply translation
            if (r.TranslationDelta.HasValue)
            {
                Float3 worldDelta = r.TranslationDelta.Value;
                foreach (var go in Selection.GetSelected<GameObject>())
                {
                    if (TryResolveUiParentToWorld(go, out GameCanvas uiCanvas, out RectTransform uiRt, out Float4x4 parentToWorld))
                    {
                        uiCanvas.RebuildIfDirty();
                        Float4x4 inv = parentToWorld.Invert();
                        Float3 localDelta = Float4x4.TransformPoint(worldDelta, inv) - Float4x4.TransformPoint(Float3.Zero, inv);
                        uiRt.AnchoredPosition += new Float2(localDelta.X, localDelta.Y);
                        if (MathF.Abs(localDelta.Z) > 1e-6f)
                        {
                            Float3 lp = uiRt.LocalPosition;
                            uiRt.LocalPosition = new Float3(lp.X, lp.Y, lp.Z + localDelta.Z);
                            uiRt.MarkLayoutDirty();
                        }
                    }
                    else
                    {
                        go.Transform.Position += worldDelta;
                    }
                }

                // V vertex snapping: pull the selection so the gizmo center lands on the mesh
                // vertex of an unselected object nearest to the cursor (Unity's V snap, simplified
                // to the pivot rather than a grabbed source vertex).
                if (Input.GetKey(KeyCode.V))
                {
                    var target = VertexSnap.FindNearestVertexToCursor(
                        scene, cam, mouseLocal, new Float2(width, height), 25f);
                    if (target.HasValue)
                    {
                        Float3 snapOffset = target.Value - (center + worldDelta);
                        foreach (var go in Selection.GetSelected<GameObject>())
                        {
                            if (go.RectTransform == null)
                                go.Transform.Position += snapOffset;
                        }
                    }
                }
            }

            // Apply rotation. In Center pivot mode the whole selection turns around the shared
            // gizmo center (Unity behavior); positions orbit it while each object also spins.
            // Pivot mode rotates every object around its own origin.
            if (r.RotationDelta.HasValue && r.RotationAxis.HasValue)
            {
                var rotDelta = Quaternion.AxisAngle(r.RotationAxis.Value, r.RotationDelta.Value);
                bool aroundCenter = _settings.Pivot == PivotMode.Center;
                foreach (var go in Selection.GetSelected<GameObject>())
                {
                    if (go.RectTransform is { } uiRt)
                    {
                        uiRt.LocalRotation = rotDelta * uiRt.LocalRotation;
                        uiRt.MarkLayoutDirty();
                    }
                    else
                    {
                        if (aroundCenter)
                            go.Transform.Position = center + rotDelta * (go.Transform.Position - center);
                        go.Transform.Rotation = rotDelta * go.Transform.Rotation;
                    }
                }
            }

            // Apply scale; Center pivot also scales the offsets from the shared center.
            ApplyScaleResult(r, center);
            if (r.Scale.HasValue)
            {
                foreach (var go in Selection.GetSelected<GameObject>())
                    go.RectTransform?.MarkLayoutDirty();
            }

            EditorSceneManager.MarkDirty();
            _renderSchedule.Invalidate();
            return true;
        }

        return false;
    }

    internal void ValidateTransformSelection()
    {
        if ((_wasGizmoActive && _dragSelectionVersion != Selection.ChangeVersion) || _scaleDrag.SelectionChanged)
            StopTransformDrag();
    }

    internal void UpdateTransformDragLifetime(bool active)
    {
        if (active && !_wasGizmoActive)
        {
            _dragSelectionVersion = Selection.ChangeVersion;
            Undo.BeginContinuous(Selection.GetSelected<GameObject>().ToArray(), "Transform");
        }
        if (!active && _wasGizmoActive)
        {
            Undo.EndContinuous();
            // Suppress the viewport OnClick emitted on the same mouse-up that ends a gizmo drag.
            if (Input.GetMouseButtonUp(0))
                _skipNextClick = true;
        }
        _wasGizmoActive = active;
        if (!active) _scaleDrag.Clear();
    }

    private void StopTransformDrag()
    {
        _transformGizmo?.CancelDrag();
        UpdateTransformDragLifetime(false);
    }

    internal void ApplyScaleResult(Gizmo.GizmoResult result, Float3 center)
    {
        if (result.Scale is not { } multiplier) return;
        if (!_scaleDrag.Active) _scaleDrag.Begin(center, _settings.Pivot == PivotMode.Center);
        _scaleDrag.Apply(multiplier);
    }

    // ================================================================
    //  View Manipulator (orientation cube)
    // ================================================================

    private void DrawSpeedIndicator(Paper paper, Scribe.FontFile font, float width, float height)
    {
        if (_editorCamera == null) return;

        double elapsed = Time.UnscaledTotalTime - _editorCamera.SpeedChangedTime;
        if (elapsed > 1.5) return; // Show for 1.5 seconds

        float alpha = elapsed < 1.0 ? 1f : 1f - (float)(elapsed - 1.0) / 0.5f;
        byte a = (byte)(alpha * 180);
        byte ta = (byte)(alpha * 255);

        float boxW = 80, boxH = 32;
        float x = (width - boxW) / 2f;
        float y = (height - boxH) / 2f;

        paper.Box("sv_speed_hud")
            .PositionType(PositionType.SelfDirected)
            .Position(x, y).Size(boxW, boxH)
            .BackgroundColor(Color.FromArgb(a, EditorTheme.Neutral400))
            .Rounded(6)
            .IsNotInteractable()
            .Text($"{_editorCamera.MoveSpeed:F1}", font)
            .TextColor(Color.FromArgb(ta, EditorTheme.Ink500))
            .FontSize(18f)
            .Alignment(TextAlignment.MiddleCenter);
    }

    public override void OnClosed()
    {
        if (ActiveSceneViewEditor is ColliderSceneEditor edit &&
            (s_openPanels.Count <= 1 || edit.OwnsDrag(_editorCamera?.Camera)))
            DeactivateSceneViewEditor();
        StopTransformDrag();
        if (ActiveSceneViewEditor is Joint2DSceneEditor joint &&
            (s_openPanels.Count <= 1 || joint.OwnsDrag(_editorCamera?.Camera)))
            DeactivateSceneViewEditor();
        if (ActiveSceneViewEditor is SpriteSkinSceneEditor skin &&
            (s_openPanels.Count <= 1 || skin.OwnsDrag(_editorCamera?.Camera)))
            DeactivateSceneViewEditor();
        _debugModePopup?.Release();
        _drawModesPopup?.Release();
        _toolsPopup?.Release();
        _gridSettingsPopup?.Release();
        _gridPopup?.Release();
        _overlays.CancelInput();
        if (ReferenceEquals(ActiveInstance, this))
        {
            ActiveInstance = null;
            ActiveCamera = null;
        }
        s_openPanels.Remove(this);
        _cachedOutlineSelectionVersion = -1;
        _cachedOutlineSceneStructureVersion = -1;
        _outlineTargets.Clear();
        _cameraPreview?.Dispose();
        _cameraPreview = null;
        _previewCamera = null;
        _editorCamera?.Dispose();
        _editorCamera = null;
    }

    private void DrawViewManipulator(Paper paper, Scribe.FontFile font, float width, float height)
    {
        if (_editorCamera == null || _settings.Is2D) return;

        _viewManipulator ??= new Gizmo.ViewManipulatorGizmo();

        // The matched Unity 7 baseline at 96 DPI uses a roughly 55px orientation backdrop
        // with about 20px of right inset. Keep the label within the same compact widget area.
        const float gizmoSize = 56f;
        _viewManipulator.SetCamera(_editorCamera.Camera.GameObject.Transform.Forward,
            _editorCamera.Camera.GameObject.Transform.Up);

        paper.Box("sv_view_manip")
            .PositionType(PositionType.SelfDirected)
            .Position(width - gizmoSize - 20, 8 + _overlays.TopToolbarHeight)
            .Size(gizmoSize, gizmoSize + 18)
            .OnRightClick(_ => ShowViewCubeMenu(paper))
            .OnPostLayout((handle, rect) => paper.DrawForeground(ref handle, (canvas, r) =>
            {
                // Closing the tab during input detaches the camera before foreground paint.
                if (_editorCamera == null) return;
                _viewManipulator.SetRect(r);

                bool blockPicking = (_transformGizmo?.IsOver ?? false)
                    || _rubberBand.Active
                    || Input.IsAltPressed
                    || Input.GetMouseButton(1)
                    || Input.GetMouseButton(2)
                    || GizmosWindow.IsAnyOpen
                    || ContextMenu.IsOpen
                    || Modal.IsOpen;
                bool clicked = Input.GetMouseButtonDown(0);
                Float2 mousePos = paper.PointerPos;

                if (_viewManipulator.Update(canvas, font, mousePos, clicked, blockPicking,
                    _editorCamera.IsOrthographic, out var newForward, out bool toggleOrtho))
                {
                    _skipNextClick = true;
                    if (toggleOrtho)
                        SetViewOrthographic(!_settings.ViewOrthographic);
                    else
                        SnapView(newForward);
                }
            }));
    }

    private void ShowViewCubeMenu(Paper paper)
    {
        Float3 forward = _editorCamera != null
            ? _editorCamera.Camera.GameObject.Transform.Forward
            : Float3.UnitZ;
        Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
        {
            menu.Item(Loc.Get("scene.view_free"), () => { }, on: !IsStandardView(forward));
            menu.Item(Loc.Get("scene.view_right"), () => SnapView(new Float3(-1, 0, 0)),
                on: IsLookingAlong(forward, new Float3(-1, 0, 0)));
            menu.Item(Loc.Get("scene.view_top"), () => SnapView(new Float3(0, -1, 0)),
                on: IsLookingAlong(forward, new Float3(0, -1, 0)));
            menu.Item(Loc.Get("scene.view_front"), () => SnapView(new Float3(0, 0, -1)),
                on: IsLookingAlong(forward, new Float3(0, 0, -1)));
            menu.Item(Loc.Get("scene.view_left"), () => SnapView(new Float3(1, 0, 0)),
                on: IsLookingAlong(forward, new Float3(1, 0, 0)));
            menu.Item(Loc.Get("scene.view_bottom"), () => SnapView(new Float3(0, 1, 0)),
                on: IsLookingAlong(forward, new Float3(0, 1, 0)));
            menu.Item(Loc.Get("scene.view_back"), () => SnapView(new Float3(0, 0, 1)),
                on: IsLookingAlong(forward, new Float3(0, 0, 1)));
            menu.Separator();
            menu.Toggle(Loc.Get("scene.view_perspective"),
                () => SetViewOrthographic(!_settings.ViewOrthographic),
                () => !_settings.ViewOrthographic);
            menu.Toggle(Loc.Get("scene.view_show_background"),
                ToggleShowBackground,
                () => _settings.ShowBackground);
        });
    }

    private void SnapView(Float3 forward)
    {
        if (_editorCamera == null) return;
        _editorCamera.LookAlong(forward);
        InvalidateRender();
    }

    private void SetViewOrthographic(bool orthographic)
    {
        _settings.ViewOrthographic = orthographic;
        if (!orthographic) _settings.Is2D = false;
        _editorCamera?.SetProjectionOrthographic(orthographic);
        InvalidateRender();
    }

    internal static bool IsLookingAlong(Float3 forward, Float3 axis, float epsilon = 0.02f)
    {
        float len = Float3.Length(forward);
        if (len < 1e-6f) return false;
        return Float3.Dot(forward / len, axis) > 1f - epsilon;
    }

    private static bool IsStandardView(Float3 forward)
        => IsLookingAlong(forward, new Float3(-1, 0, 0))
        || IsLookingAlong(forward, new Float3(0, -1, 0))
        || IsLookingAlong(forward, new Float3(0, 0, -1))
        || IsLookingAlong(forward, new Float3(1, 0, 0))
        || IsLookingAlong(forward, new Float3(0, 1, 0))
        || IsLookingAlong(forward, new Float3(0, 0, 1));
}
