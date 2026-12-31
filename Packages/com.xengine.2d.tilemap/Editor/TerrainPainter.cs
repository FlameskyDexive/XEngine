// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;
using XEngine.Vector.Geometry;
using XEngine.Vector.Spatial;

namespace XEngine.Tilemaps.Editor;

/// <summary>Dockable terrain and exact-tile brush with one undo record per stroke.</summary>
public sealed class TerrainPainter : DockPanel
{
    private enum Tool { Paint, Erase, Box, Fill, Pick, Pan }
    private static readonly string[] Tools = ["Paint", "Erase", "Box", "Fill", "Pick", "Pan"];
    private TerrainTilemap? _map;
    private Tool _tool;
    internal static int BrushValue = 1;
    internal static void SelectLayer(TerrainTilemap map)
    {
        if (BrushValue < 0 && ~BrushValue / map.AtlasColumns < map.AtlasRows) return;
        for (int i = 0; i < map.Brushes.Count; i++)
            if (map.Brushes[i]?.Id == BrushValue) return;
        BrushValue = map.Brushes.Count > 0 ? map.Brushes[0]?.Id ?? 1 : 1;
    }
    private float _zoom = 32;
    private Float2 _center;
    private Float2 _extent;
    private (int x, int y) _start, _last;
    private bool _dragging, _atlas;
    private int _page;
    private string _hint = "";
    private Stroke? _stroke;
    private const int StripHeight = 68;
    private const int Thumb = 32;

    /// <inheritdoc/>
    public override string Title => "Tile Painter";
    /// <inheritdoc/>
    public override Float2 MinimumSize => new(420, 290);

    /// <summary>Open the painter for the currently selected terrain layer.</summary>
    [MenuItem("Window/2D/Tile Painter", priority: 42)]
    public static void Open() => EditorApplication.Instance?.OpenPanel(typeof(TerrainPainter));

    /// <inheritdoc/>
    public override void OnClosed() => Finish();

    /// <inheritdoc/>
    public override void OnGUI(Paper paper, float width, float height)
    {
        var map = Selection.ActiveObject switch
        {
            GameObject go when !go.IsDisposed => go.GetComponent<TerrainTilemap>(),
            TerrainTilemap layer when !layer.IsDisposed => layer,
            _ => null
        };
        if (!ReferenceEquals(_map, map))
        {
            Finish();
            _map = map;
            _page = 0;
            if (map is { IsDisposed: false }) SelectLayer(map);
        }
        if (map is not { IsDisposed: false } || Application.IsPlaying)
        {
            Finish();
            Origami.Label(paper, "tile_help", map is not { IsDisposed: false }
                ? "Select a Terrain Tilemap or create one in GameObject / 2D."
                : "Stop Play to edit the map.").Show();
            return;
        }

        using (paper.Row("tile_tools").Width(width).Height(30).RowBetween(4).Enter())
        {
            for (int i = 0; i < Tools.Length; i++)
            {
                Tool tool = (Tool)i;
                paper.Box(Tools[i]).Width(52).Height(26).Rounded(5)
                    .BackgroundColor(_tool == tool ? EditorTheme.Selected : EditorTheme.Hover)
                    .Text(Tools[i], EditorTheme.DefaultFont!).TextColor(EditorTheme.Ink500)
                    .Alignment(TextAlignment.MiddleCenter).OnClick(tool, SelectTool);
            }
            Origami.Button(paper, "tile_home", "1:1", Home).Show();
        }
        using (paper.Row("tile_source").Width(width).Height(30).RowBetween(4).Enter())
        {
            Origami.Button(paper, "tile_mode", _atlas ? "Atlas" : "Terrains", ToggleSource).Show();
            Origami.Button(paper, "tile_prev", "‹", PreviousPage).Show();
            Origami.Button(paper, "tile_next", "›", NextPage).Show();
            Origami.Label(paper, "tile_status", Status(map)).Show();
        }
        paper.Box("tile_palette").Width(width).Height(StripHeight).Clip()
            .OnClick(Choose).OnPostLayout((handle, _) => paper.Draw(ref handle, DrawPalette));
        _extent = new Float2(width, Math.Max(20, height - StripHeight - 88));
        paper.Box("tile_board").Width(_extent.X).Height(_extent.Y).Clip()
            .OnClick(Click).OnRightClick(Erase).OnDragStart(BeginDrag).OnDragging(Drag)
            .OnDragEnd(EndDrag).OnScroll(Zoom)
            .OnPostLayout((handle, _) => paper.Draw(ref handle, DrawBoard));
        Origami.Label(paper, "tile_hint", _hint.Length == 0
            ? "Scroll to zoom    ·    Right click erases    ·    Fill requires a closed border"
            : _hint).Show();
    }

    private int PerRow => Math.Max(1, (int)_extent.X / Thumb);
    private int Options => _map is not { IsDisposed: false } ? 0 : _atlas
        ? (int)Math.Min(int.MaxValue, (long)_map.AtlasColumns * _map.AtlasRows) : _map.Brushes.Count;
    private int Pages => (Math.Max(1, Options) - 1) / (2 * PerRow) + 1;

    private string Status(TerrainTilemap map)
    {
        string name = BrushValue < 0 ? $"Tile {~BrushValue}" : $"ID {BrushValue}";
        for (int i = 0; i < map.Brushes.Count; i++)
            if (map.Brushes[i]?.Id == BrushValue) { name = map.Brushes[i].Name; break; }
        return $"{name}   ·   {_page + 1}/{Pages}   ·   {map.CellCount} cells";
    }

    private void SelectTool(Tool tool, ClickEvent e) { _tool = tool; _hint = ""; }
    private void Home() { _center = default; _zoom = 32; }
    private void ToggleSource() { _atlas = !_atlas; _page = 0; }
    private void PreviousPage() => _page = Math.Max(0, _page - 1);
    private void NextPage() => _page = Math.Min(Pages - 1, _page + 1);

    private void Choose(ClickEvent e)
    {
        if (_map is not { IsDisposed: false }) return;
        int col = (int)e.RelativePosition.X / Thumb, row = (int)e.RelativePosition.Y / Thumb;
        int index = (_page * 2 + row) * PerRow + col;
        if (col >= PerRow || row >= 2 || index >= Options) return;
        int value = _atlas ? ~index : _map.Brushes[index]?.Id ?? 0;
        if (value == 0) return;
        BrushValue = value;
        if (_tool is Tool.Pick or Tool.Erase or Tool.Pan) _tool = Tool.Paint;
        _hint = "";
    }

    private Float2 Local(Float2 position) => new(_center.X + (position.X - _extent.X / 2) / _zoom,
        _center.Y - (position.Y - _extent.Y / 2) / _zoom);

    private (int, int) Cell(Float2 position)
    {
        var p = Local(position);
        return ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y));
    }

    private void Zoom(ScrollEvent e)
    {
        if (_dragging) return;
        var anchor = Local(e.RelativePosition);
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.25f : 0.8f), 12f, 96f);
        _center += anchor - Local(e.RelativePosition);
        e.StopPropagation();
    }

    private void Click(ClickEvent e)
    {
        if (e.Button != PaperMouseBtn.Left || _map is not { IsDisposed: false }) return;
        var (x, y) = Cell(e.RelativePosition);
        if (_tool == Tool.Pan) return;
        if (_tool == Tool.Pick)
        {
            int value = _map.GetCell(x, y);
            if (value != 0) { BrushValue = value; _atlas = value < 0; _tool = Tool.Paint; }
            return;
        }
        Start();
        if (_tool == Tool.Fill)
        {
            if (!_map.FloodFill(x, y, BrushValue)) _hint = "No change. Check for gaps or a region larger than 65,536 cells.";
        }
        else _map.SetCell(x, y, _tool == Tool.Erase ? 0 : BrushValue);
        Finish();
    }

    private void Erase(ClickEvent e)
    {
        if (_map is not { IsDisposed: false }) return;
        var (x, y) = Cell(e.RelativePosition);
        Start();
        _map.SetCell(x, y, 0);
        Finish();
    }

    private void BeginDrag(DragEvent e)
    {
        if (_map is not { IsDisposed: false } || _tool is Tool.Pick or Tool.Fill) return;
        Start(_tool != Tool.Pan);
        _dragging = true;
        // Paper tracks the press in screen coordinates even when the panel is docked.
        _start = _last = Cell(e.RelativePosition - e.TotalDelta);
    }

    private void Drag(DragEvent e)
    {
        if (!_dragging || _map is not { IsDisposed: false }) return;
        if (_tool == Tool.Pan)
        {
            _center += new Float2(-e.Delta.X, e.Delta.Y) / _zoom;
            return;
        }
        var (x, y) = Cell(e.RelativePosition);
        if (_tool is Tool.Paint or Tool.Erase)
            _map.PaintLine(_last.x, _last.y, x, y, _tool == Tool.Erase ? 0 : BrushValue);
        _last = (x, y);
    }

    private void EndDrag(DragEvent e)
    {
        if (_tool != Tool.Pan) Drag(e);
        if (_dragging && _map is { IsDisposed: false } && _tool == Tool.Box)
            _map.FillRect(_start.x, _start.y, _last.x, _last.y, BrushValue);
        Finish();
    }

    private void Start(bool editing = true)
    {
        Finish();
        _hint = "";
        if (_map is { IsDisposed: false } && editing) _stroke = new Stroke(_map);
    }

    private void Finish()
    {
        _dragging = false;
        if (_stroke != null && _map is { IsDisposed: false }) _stroke.Commit(_map);
        _stroke = null;
    }

    internal sealed class Stroke
    {
        private readonly Guid _id;
        private readonly List<(int x, int y, int before, int after)> _changes = [];

        internal Stroke(TerrainTilemap map)
        {
            _id = map.Identifier;
            map.CellChanged += Record;
        }

        private void Record(int x, int y, int before, int after) => _changes.Add((x, y, before, after));

        internal void Commit(TerrainTilemap map)
        {
            map.CellChanged -= Record;
            if (_changes.Count == 0) return;
            Undo.RegisterAction("Paint Terrain", () => Replay(false), () => Replay(true));
            EditorSceneManager.MarkDirty();
        }

        private void Replay(bool redo)
        {
            if (Undo.FindComponent(_id) is not TerrainTilemap map) return;
            int count = _changes.Count;
            for (int i = 0; i < count; i++)
            {
                var change = _changes[redo ? i : count - 1 - i];
                map.SetCell(change.x, change.y, redo ? change.after : change.before);
            }
            EditorSceneManager.MarkDirty();
        }
    }

    private static readonly Color32 White = new(255, 255, 255, 255);

    private void DrawPalette(Canvas canvas, Rect r)
    {
        if (_map is not { IsDisposed: false } || _map.GetAtlas() is not { } texture) return;
        _page = Math.Min(_page, Pages - 1);
        int start = _page * 2 * PerRow, end = Math.Min(Options, start + 2 * PerRow);
        for (int i = start; i < end; i++)
        {
            int index = i - start;
            float x = r.Min.X + index % PerRow * Thumb, y = r.Min.Y + index / PerRow * Thumb;
            int value = _atlas ? ~i : _map.Brushes[i]?.Id ?? 0;
            if (value == BrushValue) canvas.RectFilled(x, y, Thumb, Thumb, new Color32(105, 195, 255, 255));
            int tile = _atlas ? i : _map.Brushes[i]?.FirstTile ?? -1;
            canvas.SetBrushTexture(texture);
            DrawTile(canvas, _map, tile, x + 3, y + 3, Thumb - 6);
            canvas.ClearBrushTexture();
        }
    }

    private void DrawBoard(Canvas canvas, Rect r)
    {
        if (_map is not { IsDisposed: false } || _map.GetAtlas() is not { } texture) return;
        var (left, top) = Cell(default);
        var (right, bottom) = Cell(_extent);
        float ox = r.Min.X + _extent.X / 2 - _center.X * _zoom;
        float oy = r.Min.Y + _extent.Y / 2 + _center.Y * _zoom;
        canvas.RectFilled(r.Min.X, r.Min.Y, _extent.X, _extent.Y, new Color32(29, 34, 42, 255));
        canvas.SetBrushTexture(texture);
        for (int y = bottom; y <= top; y++)
            for (int x = left; x <= right; x++)
                DrawTile(canvas, _map, _map.GetTileIndex(x, y), ox + x * _zoom, oy - (y + 1) * _zoom, _zoom);
        canvas.ClearBrushTexture();
        var line = new Color32(184, 201, 224, 44);
        var axis = new Color32(184, 201, 224, 145);
        for (int x = left; x <= right; x++)
            canvas.RectFilled(ox + x * _zoom, r.Min.Y, 1, _extent.Y, x == 0 ? axis : line);
        for (int y = bottom; y <= top; y++)
            canvas.RectFilled(r.Min.X, oy - y * _zoom, _extent.X, 1, y == 0 ? axis : line);
        if (_dragging && _tool == Tool.Box)
            canvas.RectFilled(ox + Math.Min(_start.x, _last.x) * _zoom, oy - (Math.Max(_start.y, _last.y) + 1) * _zoom,
                (Math.Abs(_last.x - _start.x) + 1) * _zoom, (Math.Abs(_last.y - _start.y) + 1) * _zoom,
                new Color32(105, 195, 255, 90));
    }

    private static void DrawTile(Canvas canvas, TerrainTilemap map, int tile, float x, float y, float size)
    {
        int columns = map.AtlasColumns, rows = map.AtlasRows;
        if (tile < 0 || tile / columns >= rows) return;
        canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(x - tile % columns * size,
            y + (rows - tile / columns) * size) * Transform2D.CreateScale(columns * size, -rows * size));
        canvas.RectFilled(x, y, size, size, White);
    }
}
