// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Tilemaps.Editor;

public sealed partial class TerrainPainter
{
    private static readonly int[] Sizes = [32, 16, 24, 48, 64, 8, 12, 20, 40, 128];
    private bool _atlas, _selecting, _expanded;
    private int _firstCol, _firstRow, _perRow, _visibleRows, _thumb, _stride;
    private (int x, int y) _from, _to;

    private void Palette(Paper paper, TerrainTilemap map, float width, float height)
    {
        int size = (int)(width - 12) / map.AtlasColumns;
        if (_expanded) size = Math.Min(size, (int)(height - 8) / map.AtlasRows);
        _thumb = _atlas ? Math.Clamp(size, _expanded ? 14 : 22, 40) : 42;
        _stride = _atlas ? _thumb : 118;
        _perRow = Math.Max(1, (int)(width - 12) / _stride);
        _visibleRows = Math.Max(1, (int)(height - 8) / _thumb);
        ClampScroll(map);
        using (paper.Row("tile_source").Width(width).Height(31).ChildLeft(7).RowBetween(5).Enter())
        {
            Button(paper, "tile_terrains", "Terrains", 75, "Automatic terrain connections", ShowTerrains, !_atlas);
            Button(paper, "tile_atlas", "Atlas", 58, "Fixed tiles and stamps", ShowAtlas, _atlas);
            if (_atlas)
            {
                if (!map.Atlas.IsExplicitNull) Button(paper, "tile_slice", "Slice...", 56, "Change tile size", OpenSizes);
                Button(paper, "tile_expand", _expanded ? "Board" : "Expand", 62, "Toggle full palette", Expand);
            }
            string selection = TileTools.Width * TileTools.Height > 1 ? $"{TileTools.Width} × {TileTools.Height}"
                : TileTools.Value < 0 ? $"Tile {~TileTools.Value}" : $"ID {TileTools.Value}";
            string status = _atlas ? $"{selection}   ·   {map.AtlasColumns} × {map.AtlasRows}"
                : $"{map.CellCount} cells   ·   Drop texture below";
            paper.Box("tile_status").Size(width - (_atlas ? 292 : 162), 25)
                .Text(status, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleRight).Clip();
        }
        if (DragDrop.Payload is AssetDragPayload payload && (DragDrop.IsDragging || DragDrop.IsDropFrame))
        {
            bool ok = !payload.IsMulti && payload.AssetType == typeof(Texture2D);
            using (paper.Box("tile_drop").Size(width, height).Rounded(4).BackgroundColor(EditorTheme.Selected)
                .Text(ok ? "Drop texture to slice atlas" : "Drop a single Texture2D", EditorTheme.DefaultFont!)
                .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter).Enter())
            {
                if (paper.IsParentHovered && DragDrop.IsDragging)
                    DragDrop.SetVisualMode(paper, ok ? DragVisualMode.Link : DragVisualMode.Rejected);
                if (ok && paper.IsParentHovered && DragDrop.IsDropFrameFor(paper))
                {
                    DragDrop.EndDrag();
                    Drop(map, payload.AssetGuid);
                }
            }
            return;
        }
        paper.Box("tile_palette").Size(width, height).Clip().BackgroundColor(EditorTheme.Toolbar)
            .Tooltip(_atlas ? "Drag to select tiles. Wheel scrolls rows, Shift + wheel scrolls columns."
                : "Choose a terrain or drop a texture here.")
            .OnClick(PaletteClick).OnDragStart(PaletteStart).OnDragging(PaletteDrag)
            .OnDragEnd(PaletteEnd).OnScroll(ScrollPalette)
            .OnPostLayout((handle, _) =>
            {
                _paletteId = handle.Data.ID;
                paper.Draw(ref handle, DrawPalette);
            });
    }

    private void ShowTerrains() => Source(false);
    private void ShowAtlas() => Source(true);
    private void OpenSizes() => ContextMenu.ShowAtPointer(SizesMenu);
    private void Expand() { _expanded = !_expanded; _firstCol = _firstRow = 0; }

    private void Source(bool atlas)
    {
        _atlas = atlas;
        _expanded = false;
        _firstCol = _firstRow = 0;
        _selecting = false;
    }

    private void ClampScroll(TerrainTilemap map)
    {
        int rows = _atlas ? map.AtlasRows : (map.Brushes.Count + _perRow - 1) / _perRow;
        _firstCol = Math.Clamp(_firstCol, 0, _atlas ? Math.Max(0, map.AtlasColumns - _perRow) : 0);
        _firstRow = Math.Clamp(_firstRow, 0, Math.Max(0, rows - _visibleRows));
    }

    private void ScrollPalette(ScrollEvent e)
    {
        if (_map is null) return;
        int delta = e.Delta > 0 ? -1 : 1;
        if (_atlas && Input.IsShiftPressed) _firstCol += delta;
        else _firstRow += delta;
        ClampScroll(_map);
        e.StopPropagation();
    }

    private (int x, int y) At(Float2 p) => (_firstCol + Math.Max(0, ((int)p.X - 6) / _stride),
        _firstRow + Math.Max(0, ((int)p.Y - 4) / _thumb));

    private void PaletteClick(ClickEvent e)
    {
        if (_map is not { IsDisposed: false } || e.Button != PaperMouseBtn.Left) return;
        var (x, y) = At(e.RelativePosition);
        if (x - _firstCol >= _perRow || y - _firstRow >= _visibleRows) return;
        Activate(_map);
        if (_atlas) TileTools.Atlas(_map, x, y, x, y);
        else if (x < _perRow && y * _perRow + x < _map.Brushes.Count)
            TileTools.Terrain(_map.Brushes[y * _perRow + x]?.Id ?? 0);
    }

    private void PaletteStart(DragEvent e)
    {
        if (!_atlas || _map is not { IsDisposed: false }) return;
        _from = At(e.RelativePosition - e.TotalDelta);
        _selecting = _from.x < _map.AtlasColumns && _from.y < _map.AtlasRows;
        PaletteDrag(e);
    }

    private void PaletteDrag(DragEvent e)
    {
        if (!_selecting || _map is null) return;
        var (x, y) = At(e.RelativePosition);
        _to = (Math.Min(_map.AtlasColumns - 1, x), Math.Min(_map.AtlasRows - 1, y));
    }

    private void PaletteEnd(DragEvent e)
    {
        if (!_selecting || _map is not { IsDisposed: false }) return;
        PaletteDrag(e);
        Activate(_map);
        TileTools.Atlas(_map, _from.x, _from.y, _to.x, _to.y);
    }

    private void DrawPalette(Canvas canvas, Rect r)
    {
        if (_map is not { IsDisposed: false } map || map.GetAtlas() is not { IsDisposed: false } texture) return;
        int startX = _selecting ? Math.Min(_from.x, _to.x) : TileTools.Left;
        int startY = _selecting ? Math.Min(_from.y, _to.y) : TileTools.Top;
        int endX = _selecting ? Math.Max(_from.x, _to.x) : startX + TileTools.Width - 1;
        int endY = _selecting ? Math.Max(_from.y, _to.y) : startY + TileTools.Height - 1;
        int cols = _atlas ? Math.Min(map.AtlasColumns - _firstCol, _perRow) : _perRow;
        int rows = _atlas ? Math.Min(map.AtlasRows - _firstRow, _visibleRows) : 1;
        for (int dy = 0; dy < rows; dy++)
            for (int dx = 0; dx < cols; dx++)
            {
                int col = _firstCol + dx, row = _firstRow + dy;
                int i = row * (_atlas ? map.AtlasColumns : _perRow) + col;
                if (!_atlas && i >= map.Brushes.Count) return;
                float x = r.Min.X + 6 + dx * _stride, y = r.Min.Y + 4 + dy * _thumb;
                bool selected = _atlas ? startX >= 0 && col >= startX && col <= endX && row >= startY && row <= endY
                    : map.Brushes[i]?.Id == TileTools.Value && TileTools.Width * TileTools.Height == 1;
                if (!_atlas)
                {
                    canvas.RectFilled(x, y, _stride - 4, _thumb, selected ? new Color32(24, 91, 137, 255) : new Color32(54, 57, 63, 255));
                    canvas.SaveState();
                    canvas.IntersectScissor(x + _thumb, y, _stride - _thumb - 6, _thumb);
                    canvas.DrawText(map.Brushes[i]?.Name ?? "", x + _thumb + 3, y + 13, White, 12, EditorTheme.DefaultFont!);
                    canvas.RestoreState();
                }
                else if (selected) canvas.RectFilled(x, y, _thumb, _thumb, new Color32(105, 195, 255, 255));
                canvas.SetBrushTexture(texture);
                DrawTile(canvas, map, _atlas ? i : map.Brushes[i]?.FirstTile ?? -1, x + 2, y + 2, _thumb - 4);
                canvas.ClearBrushTexture();
            }
    }

    internal static (int cols, int rows) Slice(int w, int h, SpriteImportSettings settings)
    {
        if (settings.Mode == SpriteMode.Multiple && settings.Slices.Count > 0)
        {
            var rect = settings.Slices[0].Rect;
            bool grid = rect.Width > 0 && rect.Height > 0 && w % rect.Width == 0 && h % rect.Height == 0;
            for (int i = 0; grid && i < settings.Slices.Count; i++)
            {
                var r = settings.Slices[i].Rect;
                grid = r.Width == rect.Width && r.Height == rect.Height && r.X % rect.Width == 0 && r.Y % rect.Height == 0;
            }
            if (grid) return (w / rect.Width, h / rect.Height);
        }
        foreach (int size in Sizes)
            if (w % size == 0 && h % size == 0) return (w / size, h / size);
        return (1, 1);
    }

    private void Drop(TerrainTilemap map, Guid id)
    {
        var asset = new AssetRef<Texture2D>(id);
        asset.EnsureLoaded();
        if (asset.Res is not { IsDisposed: false } texture) { TileTools.Hint = "Texture not ready. Try again."; return; }
        var (cols, rows) = Slice((int)texture.Width, (int)texture.Height, TextureSpriteMeta.Load(id));
        if (id == map.Atlas.AssetID) { Source(true); return; }
        if (map.CellCount == 0) SetAtlas(map, asset, cols, rows);
        else ContextMenu.ShowAtPointer(menu =>
        {
            menu.Item("Add texture on a new layer", () =>
            {
                NewLayer();
                if (Selection.ActiveObject is GameObject go && go.GetComponent<TerrainTilemap>() is { } layer)
                    SetAtlas(layer, asset, cols, rows);
            });
            menu.Item("Replace atlas on " + map.GameObject.Name, () => SetAtlas(map, asset, cols, rows));
        });
    }

    private void SizesMenu(ContextBuilder menu)
    {
        if (_map is not { IsDisposed: false } map || map.GetAtlas() is not { IsDisposed: false } texture) return;
        int w = (int)texture.Width, h = (int)texture.Height;
        foreach (int size in Sizes)
        {
            if (w % size != 0 || h % size != 0) continue;
            menu.Item($"{size} px   ·   {w / size} × {h / size}", () => SetAtlas(map, map.Atlas, w / size, h / size),
                on: w / size == map.Columns && h / size == map.Rows);
        }
        menu.Item("Whole image", () => SetAtlas(map, map.Atlas, 1, 1));
        menu.Item("Reset to starter atlas", () => SetAtlas(map, default, 8, 18));
    }

    private void SetAtlas(TerrainTilemap map, AssetRef<Texture2D> atlas, int cols, int rows)
    {
        if (map.IsDisposed || Application.IsPlaying || !ReferenceEquals(map.GameObject.Scene, Scene.Current)) return;
        Activate(map);
        Undo.Snapshot(map);
        map.Atlas = atlas;
        map.Columns = cols;
        map.Rows = rows;
        map.Refresh();
        EditorSceneManager.MarkDirty();
        TileTools.SelectLayer(map);
        Source(!atlas.IsExplicitNull);
        if (_atlas) TileTools.Atlas(map, 0, 0, 0, 0);
        else TileTools.Terrain(map.Brushes.Count > 0 ? map.Brushes[0]?.Id ?? 1 : 1);
    }
}
