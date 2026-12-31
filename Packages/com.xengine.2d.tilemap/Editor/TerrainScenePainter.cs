// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.OrigamiUI.Gizmo;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

/// <summary>Optional scene brush. The palette and undo format are shared with Tile Painter.</summary>
[SceneViewEditorFor(typeof(TerrainTilemap))]
public sealed class TerrainScenePainter : ISceneViewEditor
{
    private TerrainTilemap? _map;
    private TerrainPainter.Stroke? _stroke;
    private readonly Float2[] _corners = new Float2[4];
    private bool _visible, _paint, _erase;
    private int _x, _y;

    /// <inheritdoc/>
    public bool SuppressesTransformGizmo => _paint && !Application.IsPlaying;

    /// <inheritdoc/>
    public void OnActivate(GameObject target)
    {
        _map = target.GetComponent<TerrainTilemap>();
        if (_map is { IsDisposed: false }) TerrainPainter.SelectLayer(_map);
    }

    /// <inheritdoc/>
    public void OnDeactivate()
    {
        Finish();
        _visible = false;
        _map = null;
    }

    /// <inheritdoc/>
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font)
    {
        if (_map is not { IsDisposed: false } || Application.IsPlaying) return false;
        paper.Box(id + "_brush").Size(24, 24).Rounded(4)
            .BackgroundColor(_paint ? EditorTheme.ToolbarActive : EditorTheme.Hover)
            .Text(_paint ? EditorIcons.ArrowsUpDownLeftRight : EditorIcons.Paintbrush, EditorTheme.FontIconSolid ?? font)
            .Alignment(TextAlignment.MiddleCenter).TextColor(EditorTheme.Ink500).FontSize(13)
            .Tooltip(_paint ? "Move" : "Paint terrain (Shift to erase)")
            .OnClick(_ => { Finish(); _paint = !_paint; });
        paper.Box(id + "_palette").Size(24, 24).Rounded(4).BackgroundColor(EditorTheme.Hover)
            .Text(EditorIcons.Palette, EditorTheme.FontIconSolid ?? font)
            .Alignment(TextAlignment.MiddleCenter).TextColor(EditorTheme.Ink500).FontSize(13)
            .Tooltip("Tile Palette").OnClick(_ => TerrainPainter.Open());
        return _paint;
    }

    /// <inheritdoc/>
    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay,
        Float2 mousePos, bool viewportHovered)
    {
        _visible = false;
        if (!SuppressesTransformGizmo || _map is not { IsDisposed: false } || !viewportHovered || Input.IsAltPressed ||
            Input.GetMouseButton(1) || Input.GetMouseButton(2) || viewport.Size.Y <= 0 ||
            !TryCell(_map, mouseRay, out int x, out int y))
        {
            Finish();
            return false;
        }

        _erase = Input.GetKey(KeyCode.ShiftLeft) || Input.GetKey(KeyCode.ShiftRight);
        Preview(_map, camera, viewport, x, y);
        if (Input.GetMouseButtonDown(0))
        {
            Finish();
            _stroke = new TerrainPainter.Stroke(_map);
            _x = x;
            _y = y;
        }
        if (_stroke == null) return false;
        // Grazing rays can jump kilometres in a single frame. Never bridge that gap.
        if (Math.Abs((long)x - _x) + Math.Abs((long)y - _y) > 2048)
        {
            Finish();
            return true;
        }
        _map.PaintLine(_x, _y, x, y, _erase ? 0 : TerrainPainter.BrushValue);
        _x = x;
        _y = y;
        if (!Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) Finish();
        return true;
    }

    private void Finish()
    {
        if (_map is { IsDisposed: false }) _stroke?.Commit(_map);
        _stroke = null;
    }

    internal static bool TryCell(TerrainTilemap map, Ray ray, out int x, out int y)
    {
        x = y = 0;
        Float3 origin = map.Transform.InverseTransformPoint(ray.Origin);
        Float3 direction = map.Transform.InverseTransformVector(ray.Direction);
        if (Math.Abs(direction.Z) < 1e-6f) return false;
        float distance = -origin.Z / direction.Z;
        if (distance < 0) return false;
        Float3 hit = origin + direction * distance;
        if (!float.IsFinite(hit.X) || !float.IsFinite(hit.Y)) return false;
        Grid? grid = map.GetComponentInParent<Grid>(includeSelf: true);
        if (grid is { IsDisposed: false }) grid.LocalToCell(hit, out x, out y);
        else { x = (int)MathF.Floor(hit.X); y = (int)MathF.Floor(hit.Y); }
        return true;
    }

    private void Preview(TerrainTilemap map, Camera camera, Rect viewport, int x, int y)
    {
        Grid? grid = map.GetComponentInParent<Grid>(includeSelf: true);
        Float4x4 mvp = camera.NonJitteredProjectionMatrix * camera.GetViewMatrix()
            * map.Transform.LocalToWorldMatrix;
        for (int i = 0; i < 4; i++)
        {
            int u = x + (i is 1 or 2 ? 1 : 0), v = y + (i >= 2 ? 1 : 0);
            Float3 local = grid is { IsDisposed: false } ? grid.CellToLocal(u, v) : new Float3(u, v, 0);
            if (GizmoUtils.WorldToScreen(viewport, mvp, local) is not Float2 screen) return;
            _corners[i] = screen;
        }
        _visible = true;
    }

    /// <inheritdoc/>
    public void DrawOverlay(Quill.Canvas canvas, Rect viewport)
    {
        if (!_visible) return;
        canvas.BeginPath();
        canvas.MoveTo(viewport.Min.X + _corners[0].X, viewport.Min.Y + _corners[0].Y);
        for (int i = 1; i < 4; i++)
            canvas.LineTo(viewport.Min.X + _corners[i].X, viewport.Min.Y + _corners[i].Y);
        canvas.ClosePath();
        canvas.SetStrokeColor(_erase ? new Color32(255, 122, 94, 255) : new Color32(105, 222, 255, 255));
        canvas.SetStrokeWidth(2);
        canvas.Stroke();
    }
}
