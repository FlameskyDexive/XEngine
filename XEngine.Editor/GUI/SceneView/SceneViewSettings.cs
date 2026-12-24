using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>Which point transform handles pivot around when several objects are selected.</summary>
public enum PivotMode
{
    /// <summary>The center of the whole selection.</summary>
    Center,
    /// <summary>The active object's own transform origin.</summary>
    Pivot,
}

/// <summary>Whether transform handles align to world axes or the active object's rotation.</summary>
public enum HandleOrientation
{
    Global,
    Local,
}

public enum SceneCommonDrawMode { Wireframe, Unlit, Shaded, ShadedWireframe }

/// <summary>
/// Toolbar state for one Scene view: handle pivot/orientation, grid and snapping increments, 2D mode
/// and the per-view visibility toggles. One instance per <see cref="Panels.SceneViewPanel"/> so two
/// open Scene tabs can be configured independently, matching how the rest of the panel state works.
/// </summary>
public sealed class SceneViewSettings
{
    public PivotMode Pivot = PivotMode.Center;
    public HandleOrientation Orientation = HandleOrientation.Local;

    public bool ShowGrid = true;
    private Float3 _gridSizes = Float3.One;
    private bool _gridSizeLinked = true;
    /// <summary>Linked scalar grid spacing used by the compact Scene toolbar.</summary>
    public float GridSize
    {
        get => _gridSizes.X;
        set
        {
            if (float.IsFinite(value))
            {
                float size = ClampGridSize(value);
                _gridSizes = new Float3(size, size, size);
                _gridSizeLinked = true;
            }
        }
    }

    /// <summary>Per-axis spacing used by the full Grid Settings popup.</summary>
    public Float3 GridSizes
    {
        get => _gridSizes;
        set
        {
            if (IsFinite(value))
            {
                _gridSizes = new Float3(ClampGridSize(value.X), ClampGridSize(value.Y), ClampGridSize(value.Z));
                _gridSizeLinked = NearlyEqual(_gridSizes.X, _gridSizes.Y) && NearlyEqual(_gridSizes.X, _gridSizes.Z);
            }
        }
    }

    public bool GridSizeLinked => _gridSizeLinked;
    private EditorGridAxis _gridPlane = EditorGridAxis.Y;
    public EditorGridAxis GridPlane
    {
        get => _gridPlane;
        set => _gridPlane = value is >= EditorGridAxis.X and <= EditorGridAxis.Z ? value : EditorGridAxis.Y;
    }
    public float GridOpacity { get; private set; } = 0.5f;
    public bool ShowClosestGridToHandle { get; set; }
    public Float3 GridPosition { get; private set; }
    public Float3 GridRotation { get; private set; }
    public Float3 LastCustomGridPosition { get; private set; }
    public Float3 LastCustomGridRotation { get; private set; }

    public bool CanApplyLastCustomGrid => IsWorldGrid && !IsWorld(LastCustomGridPosition, LastCustomGridRotation);
    public bool CanResetGridToWorld => !IsWorldGrid;

    private bool IsWorldGrid => IsWorld(GridPosition, GridRotation);

    public void SetGridSizeLinked(bool linked)
    {
        if (_gridSizeLinked == linked) return;
        _gridSizeLinked = linked;
        if (linked) _gridSizes = new Float3(_gridSizes.X, _gridSizes.X, _gridSizes.X);
    }

    internal void RestoreGridSizeLink(bool linked) => SetGridSizeLinked(linked);

    public void SetGridSizeAxis(int axis, float value)
    {
        if (!float.IsFinite(value) || axis is < 0 or > 2) return;
        float size = ClampGridSize(value);
        if (_gridSizeLinked) _gridSizes = new Float3(size, size, size);
        else _gridSizes = axis switch
        {
            0 => new Float3(size, _gridSizes.Y, _gridSizes.Z),
            1 => new Float3(_gridSizes.X, size, _gridSizes.Z),
            _ => new Float3(_gridSizes.X, _gridSizes.Y, size),
        };
    }

    public void SetGridOpacity(float value)
    {
        if (float.IsFinite(value)) GridOpacity = Math.Clamp(value, 0f, 1f);
    }

    public void SetGridPosition(Float3 position)
    {
        if (!IsFinite(position)) return;
        if (IsWorldGrid) { LastCustomGridPosition = GridPosition; LastCustomGridRotation = GridRotation; }
        GridPosition = position;
    }

    public void SetGridRotation(Float3 eulerDegrees)
    {
        if (!IsFinite(eulerDegrees)) return;
        if (IsWorldGrid) { LastCustomGridPosition = GridPosition; LastCustomGridRotation = GridRotation; }
        GridRotation = eulerDegrees;
    }

    public bool CopyGridTransformFromActiveObject()
    {
        if (Selection.GetActiveAs<GameObject>() is not { } active) return false;
        if (IsWorldGrid) { LastCustomGridPosition = GridPosition; LastCustomGridRotation = GridRotation; }
        GridPosition = active.Transform.Position;
        GridRotation = Quaternion.ToEuler(active.Transform.Rotation);
        return true;
    }

    public void ApplyLastCustomGrid()
    {
        if (!CanApplyLastCustomGrid) return;
        GridPosition = LastCustomGridPosition;
        GridRotation = LastCustomGridRotation;
    }

    public void ResetGridToWorld()
    {
        if (!IsWorldGrid) { LastCustomGridPosition = GridPosition; LastCustomGridRotation = GridRotation; }
        GridPosition = Float3.Zero;
        GridRotation = Float3.Zero;
    }

    public void ResetGridVisualSettings()
    {
        ShowGrid = true;
        ShowClosestGridToHandle = false;
        GridPlane = EditorGridAxis.Y;
        SetGridOpacity(0.5f);
        GridSize = 1f;
        GridPosition = Float3.Zero;
        GridRotation = Float3.Zero;
        LastCustomGridPosition = Float3.Zero;
        LastCustomGridRotation = Float3.Zero;
    }

    /// <summary>Restore the Grid and Snap Settings popup to Unity 7's default values.</summary>
    public void ResetGridSnapSettings()
    {
        ResetGridVisualSettings();
        MoveSnapSizes = new Float3(0.25f, 0.25f, 0.25f);
        RestoreMoveSnapLink(true);
        MoveSnapEnabled = false;
        AngleSnapEnabled = false;
        ScaleSnapEnabled = false;
        RotateSnap = 15f;
        ScaleSnap = 1f;
    }

    internal void RestoreGridTransform(Float3 position, Float3 rotation,
        Float3 lastPosition, Float3 lastRotation)
    {
        GridPosition = IsFinite(position) ? position : Float3.Zero;
        GridRotation = IsFinite(rotation) ? rotation : Float3.Zero;
        LastCustomGridPosition = IsFinite(lastPosition) ? lastPosition : Float3.Zero;
        LastCustomGridRotation = IsFinite(lastRotation) ? lastRotation : Float3.Zero;
    }

    internal EditorGridParameters CreateGridParameters(Float3 handlePosition, bool hasHandle,
        EditorGridAxis? axisOverride = null)
        => new(_gridSizes, axisOverride ?? GridPlane, GridOpacity, ShowClosestGridToHandle,
            GridPosition, GridRotation, handlePosition, hasHandle);

    private static float ClampGridSize(float value)
        => Math.Clamp(value, EditorGridParameters.MinimumCellSize, EditorGridParameters.MaximumCellSize);

    private static bool IsFinite(Float3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool NearlyEqual(float left, float right) => MathF.Abs(left - right) <= 0.0001f;

    private static bool IsWorld(Float3 position, Float3 rotation)
        => Float3.LengthSquared(position) < 1e-8f
            && MathF.Abs(rotation.X % 360f) < 0.0001f
            && MathF.Abs(rotation.Y % 360f) < 0.0001f
            && MathF.Abs(rotation.Z % 360f) < 0.0001f;

    public bool MoveSnapEnabled;
    public bool AngleSnapEnabled;
    public bool ScaleSnapEnabled;
    /// <summary>Legacy all-three toggle. Independent consumers use their own flags.</summary>
    public bool SnapEnabled
    {
        get => MoveSnapEnabled && AngleSnapEnabled && ScaleSnapEnabled;
        set => MoveSnapEnabled = AngleSnapEnabled = ScaleSnapEnabled = value;
    }

    private Float3 _moveSnapSizes = new(0.25f, 0.25f, 0.25f);
    private bool _moveSnapLinked = true;
    public Float3 MoveSnapSizes
    {
        get => _moveSnapSizes;
        set
        {
            if (!IsFinite(value) || value.X < 0f || value.Y < 0f || value.Z < 0f) return;
            _moveSnapSizes = new Float3(Math.Clamp(value.X, 0f, EditorGridParameters.MaximumCellSize),
                Math.Clamp(value.Y, 0f, EditorGridParameters.MaximumCellSize),
                Math.Clamp(value.Z, 0f, EditorGridParameters.MaximumCellSize));
            _moveSnapLinked = NearlyEqual(_moveSnapSizes.X, _moveSnapSizes.Y)
                && NearlyEqual(_moveSnapSizes.X, _moveSnapSizes.Z);
        }
    }
    public bool MoveSnapLinked => _moveSnapLinked;
    /// <summary>Compact toolbar scalar; editing it links all three axes.</summary>
    public float MoveSnap
    {
        get => _moveSnapSizes.X;
        set
        {
            if (!float.IsFinite(value) || value < 0f) return;
            float step = Math.Clamp(value, 0f, EditorGridParameters.MaximumCellSize);
            _moveSnapSizes = new Float3(step, step, step);
            _moveSnapLinked = true;
        }
    }

    public void SetMoveSnapLinked(bool linked)
    {
        if (_moveSnapLinked == linked) return;
        _moveSnapLinked = linked;
        if (linked) _moveSnapSizes = new Float3(_moveSnapSizes.X, _moveSnapSizes.X, _moveSnapSizes.X);
    }

    public void SetMoveSnapAxis(int axis, float value)
    {
        if (axis is < 0 or > 2 || !float.IsFinite(value) || value < 0f) return;
        float step = Math.Clamp(value, 0f, EditorGridParameters.MaximumCellSize);
        _moveSnapSizes = _moveSnapLinked ? new Float3(step, step, step) : axis switch
        {
            0 => new Float3(step, _moveSnapSizes.Y, _moveSnapSizes.Z),
            1 => new Float3(_moveSnapSizes.X, step, _moveSnapSizes.Z),
            _ => new Float3(_moveSnapSizes.X, _moveSnapSizes.Y, step),
        };
    }

    internal void RestoreMoveSnapLink(bool linked) => SetMoveSnapLinked(linked);

    internal void ConfigureSnapping(XEngine.OrigamiUI.Gizmo.TransformGizmo gizmo, bool temporaryOverride)
    {
        gizmo.Snapping = temporaryOverride;
        gizmo.MoveSnapping = MoveSnapEnabled;
        gizmo.AngleSnapping = AngleSnapEnabled;
        gizmo.ScaleSnapping = ScaleSnapEnabled;
        gizmo.MoveSnapSize = _moveSnapSizes;
        gizmo.SnapDistance = MoveSnap;
        gizmo.SnapAngle = MathF.Max(0.01f, RotateSnap);
        gizmo.SnapScale = MathF.Max(0.0001f, ScaleSnap);
    }
    public float RotateSnap = 15f;
    public float ScaleSnap = 1f;

    /// <summary>Orthographic, axis-aligned view for 2D work.</summary>
    public bool Is2D;

    /// <summary>
    /// Orthographic projection from the view cube's Iso toggle, independent of <see cref="Is2D"/>.
    /// 2D mode also implies this; turning 2D off restores perspective unless Iso is still on.
    /// </summary>
    public bool ViewOrthographic;

    /// <summary>Whether scene audio is audible while not in play mode (Unity's speaker toggle).</summary>
    public bool AudioEnabled = true;

    /// <summary>Apply the main camera's image effects to the Scene view (Unity's "fx" toggle).</summary>
    public bool EffectsEnabled = true;

    /// <summary>
    /// Continuously repaint the Scene view while the editor window is focused (Unity 7
    /// <c>SceneViewState.m_AlwaysRefresh</c>). Off by default; automatically pauses when unfocused.
    /// </summary>
    public bool AlwaysRefresh;

    public bool ShowGizmos = true;

    /// <summary>
    /// Selection highlighting, delegated to the shared <see cref="GizmoSettings"/> so the Gizmos
    /// window reports the same state in the Scene and Game views (Unity keeps these global too).
    /// True while either the silhouette outline or the wireframe bounds box is on.
    /// </summary>
    public bool ShowSelectionOutline
    {
        get => GizmoSettings.SelectionOutline || GizmoSettings.SelectionWire;
        set { GizmoSettings.SelectionOutline = value; GizmoSettings.SelectionWire = value; }
    }

    /// <summary>Show the skybox (or scene background) behind the Scene view, matching Unity's default.</summary>
    public bool ShowBackground = true;

    private Runtime.Rendering.DebugViewMode _drawMode = Runtime.Rendering.DebugViewMode.Shaded;
    /// <summary>The rendering mode. Common shaded/unlit controls additionally set scene lighting.</summary>
    public Runtime.Rendering.DebugViewMode DrawMode
    {
        get => _drawMode;
        set
        {
            _drawMode = value;
            if (IsDebugMode(value)) LastDebugDrawMode = value;
        }
    }

    /// <summary>XEngine's supported debug default; Unity's Contributors/Receivers is unavailable.</summary>
    public Runtime.Rendering.DebugViewMode LastDebugDrawMode { get; private set; } = Runtime.Rendering.DebugViewMode.Overdraw;

    internal static bool IsDebugMode(Runtime.Rendering.DebugViewMode mode)
        => mode is Runtime.Rendering.DebugViewMode.Overdraw or Runtime.Rendering.DebugViewMode.Unlit;

    public bool IsCommonModeSelected(SceneCommonDrawMode mode) => mode switch
    {
        SceneCommonDrawMode.Wireframe => DrawMode == Runtime.Rendering.DebugViewMode.Wireframe,
        SceneCommonDrawMode.ShadedWireframe => DrawMode == Runtime.Rendering.DebugViewMode.ShadedWireframe,
        SceneCommonDrawMode.Unlit => DrawMode == Runtime.Rendering.DebugViewMode.Shaded && !SceneLightingEnabled,
        SceneCommonDrawMode.Shaded => DrawMode == Runtime.Rendering.DebugViewMode.Shaded && SceneLightingEnabled,
        _ => false,
    };

    public void SelectCommonMode(SceneCommonDrawMode mode)
    {
        DrawMode = mode switch
        {
            SceneCommonDrawMode.Wireframe => Runtime.Rendering.DebugViewMode.Wireframe,
            SceneCommonDrawMode.ShadedWireframe => Runtime.Rendering.DebugViewMode.ShadedWireframe,
            SceneCommonDrawMode.Unlit or SceneCommonDrawMode.Shaded => Runtime.Rendering.DebugViewMode.Shaded,
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        SceneLightingEnabled = mode != SceneCommonDrawMode.Unlit;
    }

    public void SelectDebugMode(Runtime.Rendering.DebugViewMode mode)
    {
        if (!IsDebugMode(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        DrawMode = mode;
        SceneLightingEnabled = true;
    }

    public void ToggleLastDebugMode()
    {
        DrawMode = DrawMode == LastDebugDrawMode ? Runtime.Rendering.DebugViewMode.Shaded : LastDebugDrawMode;
        SceneLightingEnabled = true;
    }

    internal void RestoreLastDebugMode(Runtime.Rendering.DebugViewMode mode)
    { if (IsDebugMode(mode)) LastDebugDrawMode = mode; }

    /// <summary>
    /// Use authored scene lights, or the editor camera's default lighting. Independent of draw mode.
    /// </summary>
    public bool SceneLightingEnabled { get; set; } = true;

    /// <summary>
    /// ★ M7 — Draw the selection as a screen-space silhouette outline (Unity's orange ring). This is
    /// the Gizmos window's "Selection Outline" row; the axis-aligned bounds box became its own
    /// "Selection Wire" row, so the two are independent instead of either/or.
    /// </summary>
    public bool UseSilhouetteOutline
    {
        get => GizmoSettings.SelectionOutline;
        set => GizmoSettings.SelectionOutline = value;
    }
}
