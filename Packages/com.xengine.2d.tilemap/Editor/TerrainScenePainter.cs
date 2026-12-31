// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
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
    private readonly TileGesture _gesture = new();
    private readonly TilePreview _preview = new();
    private bool _visible;
    private Rect _viewport;
    private Float4x4 _mvp;
    private static readonly string[] Icons =
        [EditorIcons.Paintbrush, EditorIcons.VectorSquare, EditorIcons.EyeDropper, EditorIcons.Eraser, EditorIcons.SquareMinus, EditorIcons.FillDrip];

    /// <inheritdoc/>
    public bool SuppressesTransformGizmo => TileTools.Enabled && !Application.IsPlaying
        && _map is { IsDisposed: false } && !TileTools.NeedsAtlas(_map);

    /// <inheritdoc/>
    public void OnActivate(GameObject target)
    {
        _map = target.GetComponent<TerrainTilemap>();
        if (_map is { IsDisposed: false }) TileTools.SelectLayer(_map);
    }

    /// <inheritdoc/>
    public void OnDeactivate()
    {
        _gesture.Finish();
        _visible = false;
        _map = null;
    }

    /// <inheritdoc/>
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font)
    {
        if (_map is not { IsDisposed: false } || Application.IsPlaying) return false;
        bool ready = !TileTools.NeedsAtlas(_map);
        if (ready && TileTools.Enabled)
            paper.Box(id + "_exit").Size(24, 24).Rounded(4).BackgroundColor(EditorTheme.Hover)
                .Text(EditorIcons.ArrowsUpDownLeftRight, EditorTheme.FontIconSolid ?? font)
                .Alignment(TextAlignment.MiddleCenter).TextColor(EditorTheme.Ink500).FontSize(13)
                .Tooltip("Move (Esc)").OnClick(_ => { _gesture.Finish(); TileTools.Enabled = false; });
        int count = !ready ? 0 : TileTools.Enabled ? Icons.Length : 1;
        for (int i = 0; i < count; i++)
        {
            TileTool tool = (TileTool)i;
            paper.Box(id + TileTools.Names[i]).Size(24, 24).Rounded(4)
                .BackgroundColor(TileTools.Enabled && TileTools.Tool == tool ? EditorTheme.ToolbarActive : EditorTheme.Hover)
                .Text(Icons[i], EditorTheme.FontIconSolid ?? font)
                .Alignment(TextAlignment.MiddleCenter).TextColor(EditorTheme.Ink500).FontSize(13)
                .Tooltip(TileTools.Hints[i]).OnClick(tool, static (t, _) => TileTools.Choose(t));
        }
        paper.Box(id + "_palette").Size(24, 24).Rounded(4).BackgroundColor(EditorTheme.Hover)
            .Text(EditorIcons.Palette, EditorTheme.FontIconSolid ?? font)
            .Alignment(TextAlignment.MiddleCenter).TextColor(EditorTheme.Ink500).FontSize(13)
            .Tooltip("Tile Palette").OnClick(_ => TerrainPainter.Open());
        return ready && TileTools.Enabled;
    }

    /// <inheritdoc/>
    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay,
        Float2 mousePos, bool viewportHovered)
    {
        _visible = false;
        // SceneView only starts camera navigation if it receives the button-down frame.
        // Finish a freehand stroke or discard an unfinished box before handing it over.
        if (Input.GetMouseButton(2))
        {
            _gesture.Finish();
            return false;
        }
        // SceneView dispatches Click and marquee selection from Paper after this callback.
        // Claim the release even if the gesture was cancelled or runtime input missed the press.
        var paper = Origami.ActivePaper;
        bool pressed = Input.GetMouseButtonDown(0) || paper?.IsPointerPressed(PaperMouseBtn.Left) == true;
        bool held = Input.GetMouseButton(0) || paper?.IsPointerDown(PaperMouseBtn.Left) == true;
        bool released = Input.GetMouseButtonUp(0) || paper?.IsPointerReleased(PaperMouseBtn.Left) == true;
        bool captured = _gesture.Active;
        if (captured && Input.GetKeyDown(KeyCode.Escape))
        {
            _gesture.Finish();
            return true;
        }
        if (viewportHovered && !Application.IsPlaying && _map is { IsDisposed: false } && !TileTools.NeedsAtlas(_map))
            TileTools.Shortcuts();
        bool editing = SuppressesTransformGizmo;
        bool consumed = captured || (editing && (pressed || held || released));
        if (!editing || _map is not { IsDisposed: false } || !viewportHovered ||
            Input.IsAltPressed || Input.GetMouseButton(1) ||
            DragDrop.IsDragging || DragDrop.IsDropFrame || Modal.IsOpen || viewport.Size.Y <= 0 ||
            !TryCell(_map, mouseRay, out int x, out int y))
        {
            _gesture.Finish();
            return consumed;
        }

        if (!TileTools.SameSheet(_map)) TileTools.SelectLayer(_map);
        if (pressed && !captured) _gesture.Begin(_map, TileTools.Effective, x, y);
        if (_gesture.Active)
        {
            if (released) _gesture.End(x, y);
            else if (!held) _gesture.Finish();
            else _gesture.Drag(x, y);
        }
        _mvp = camera.NonJitteredProjectionMatrix * camera.GetViewMatrix() * _map.Transform.LocalToWorldMatrix;
        _viewport = viewport;
        _preview.Prepare(_map, _gesture, x, y);
        _visible = true;
        return consumed;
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

    /// <inheritdoc/>
    public void DrawOverlay(Quill.Canvas canvas, Rect viewport)
    {
        if (_visible && SuppressesTransformGizmo && !Input.IsAltPressed && _map is { IsDisposed: false })
            _preview.DrawScene(canvas, viewport, _map, _mvp, _viewport);
    }
}
