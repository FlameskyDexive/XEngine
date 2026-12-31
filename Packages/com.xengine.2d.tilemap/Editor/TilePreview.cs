// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;
using XEngine.Vector.Geometry;
using XEngine.Vector.Spatial;
using XEngine.OrigamiUI.Gizmo;

namespace XEngine.Tilemaps.Editor;

// The preview is a sparse overlay. Never put temporary hover cells into the scene.
internal sealed class TilePreview
{
    private const int Budget = 256;
    private readonly Dictionary<(int, int), int> _edits = [];
    private readonly List<(int x, int y)> _queue = [];
    private readonly Dictionary<(int, int), int> _tiles = [];
    private readonly Float2[] _corners = new Float2[4];
    private TileArea _bounds;
    private TileTool _tool;
    private static readonly Color32 Tint = new(255, 255, 255, 188);
    private static readonly Color32 Red = new(255, 102, 84, 255);
    private static readonly Color32 Blue = new(105, 222, 255, 255);

    internal bool TryTile(int x, int y, out int tile) => _tiles.TryGetValue((x, y), out tile);

    internal void Prepare(TerrainTilemap map, TileGesture gesture, int x, int y)
    {
        _edits.Clear();
        _tiles.Clear();
        _tool = gesture.Active ? gesture.Tool : TileTools.Effective;
        _bounds = !gesture.Active && _tool is TileTool.Pick or TileTool.Box or TileTool.BoxErase or TileTool.Fill
            ? new TileArea(x, y, 1, 1) : gesture.Area(x, y);
        if (gesture.Active ? gesture.Erasing : _tool == TileTool.BoxErase || (_tool == TileTool.Box && Input.IsShiftPressed))
            _tool = TileTool.Erase;
        if (_tool is TileTool.Pick or TileTool.Pan || _bounds.Count > Budget) return;
        if (_tool == TileTool.Fill)
        {
            if (TileTools.Width * TileTools.Height != 1 || !Flood(map, x, y)) return;
        }
        else
        {
            for (int row = 0; row < _bounds.Height; row++)
                for (int col = 0; col < _bounds.Width; col++)
                {
                    int value = _tool == TileTool.Erase ? 0 : TileTools.At(col, row);
                    if (value != 0 || _tool == TileTool.Erase) _edits[(_bounds.X + col, _bounds.Y - row)] = value;
                }
        }
        foreach (var (cx, cy) in _edits.Keys)
        {
            _tiles[(cx, cy)] = map.GetTileIndex(cx, cy, _edits);
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                {
                    var key = (cx + i, cy + j);
                    if (_edits.ContainsKey(key) || _tiles.ContainsKey(key) || map.GetCell(key.Item1, key.Item2) <= 0) continue;
                    int tile = map.GetTileIndex(key.Item1, key.Item2, _edits);
                    if (tile != map.GetTileIndex(key.Item1, key.Item2)) _tiles[key] = tile;
                }
        }
    }

    private bool Flood(TerrainTilemap map, int x, int y)
    {
        int source = map.GetCell(x, y);
        if (source == TileTools.Value) return false;
        _queue.Clear();
        Visit(x, y);
        for (int i = 0; i < _queue.Count; i++)
        {
            (int u, int v) = _queue[i];
            Visit(u - 1, v);
            Visit(u + 1, v);
            Visit(u, v - 1);
            Visit(u, v + 1);
            if (_queue.Count > Budget) return false;
        }
        return true;

        void Visit(int a, int b)
        {
            if (map.GetCell(a, b) == source && _edits.TryAdd((a, b), TileTools.Value)) _queue.Add((a, b));
        }
    }

    internal void DrawScene(Canvas canvas, Rect viewport, TerrainTilemap map, Float4x4 mvp, Rect local)
    {
        Grid? grid = map.GetComponentInParent<Grid>(includeSelf: true);
        canvas.SaveState();
        canvas.IntersectScissor(viewport.Min.X, viewport.Min.Y, viewport.Size.X, viewport.Size.Y);
        if (_tiles.Count > 0 && map.GetAtlas() is { IsDisposed: false } texture)
        {
            int columns = map.AtlasColumns, rows = map.AtlasRows;
            canvas.SetBrushTexture(texture);
            canvas.SetFillColor(Tint);
            foreach (var pair in _tiles)
            {
                int tile = pair.Value;
                if (tile < 0 || tile / columns >= rows) continue;
                var (x, y) = pair.Key;
                if (!Project(x, y, 1, 1)) continue;
                // Local U and V point right and up from the bottom-left vertex.
                Float2 u = _corners[1] - _corners[0], v = _corners[3] - _corners[0];
                Float2 origin = _corners[0] - u * (tile % columns) - v * (rows - 1 - tile / columns);
                canvas.SetBrushTextureTransform(new Transform2D(u.X * columns, u.Y * columns,
                    v.X * rows, v.Y * rows, origin.X, origin.Y));
                Path(canvas);
                canvas.Fill();
            }
            canvas.ClearBrushTexture();
        }
        if (Project(_bounds.X, _bounds.Y, _bounds.Width, _bounds.Height))
        {
            Path(canvas);
            if (_tool == TileTool.Erase)
            {
                canvas.SetFillColor(new Color32(255, 102, 84, 70));
                canvas.Fill();
                Path(canvas);
            }
            canvas.SetStrokeColor(_tool == TileTool.Erase ? Red : Blue);
            canvas.SetStrokeWidth(2);
            canvas.Stroke();
        }
        canvas.RestoreState();

        bool Project(int x, int y, int w, int h)
        {
            for (int i = 0; i < 4; i++)
            {
                int a = x + (i is 1 or 2 ? w : 0), b = y + 1 - (i >= 2 ? 0 : h);
                Float3 pos = grid is { IsDisposed: false } ? grid.CellToLocal(a, b) : new Float3(a, b, 0);
                if (GizmoUtils.WorldToScreen(local, mvp, pos) is not Float2 screen) return false;
                _corners[i] = screen + viewport.Min;
            }
            return true;
        }
    }

    private void Path(Canvas canvas)
    {
        canvas.BeginPath();
        canvas.MoveTo(_corners[0].X, _corners[0].Y);
        for (int i = 1; i < 4; i++) canvas.LineTo(_corners[i].X, _corners[i].Y);
        canvas.ClosePath();
    }

    internal void DrawBoardOutline(Canvas canvas, float ox, float oy, float zoom)
    {
        float x = ox + _bounds.X * zoom, y = oy - (_bounds.Y + 1) * zoom;
        float w = _bounds.Width * zoom, h = _bounds.Height * zoom;
        var color = _tool == TileTool.Erase ? Red : Blue;
        canvas.RectFilled(x, y, w, 2, color);
        canvas.RectFilled(x, y + h - 2, w, 2, color);
        canvas.RectFilled(x, y, 2, h, color);
        canvas.RectFilled(x + w - 2, y, 2, h, color);
    }
}
