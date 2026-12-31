// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Popups;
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
    private int _perRow, _thumb, _stride;
    // Fractional cells keep the atlas under the pointer, even on sub-tile drags.
    private Float2 _paletteScroll, _palettePage;
    private (int x, int y) _from, _to;

    private Texture2D? _checkedTexture;
    private (int cols, int rows) _suggested;

    private void ChooseTexture()
    {
        if (_map is not { IsDisposed: false } map) return;
        SelectorModal.Open(Ui("选择图集", "Choose atlas"), typeof(Texture2D), SelectorTabs.Assets, value =>
        {
            if (ReferenceEquals(map, _map) && value is Texture2D { IsDisposed: false } texture && texture.AssetID != Guid.Empty)
                Drop(map, texture.AssetID);
        });
    }

    private void ChooseFromZone(ClickEvent e)
    {
        if (e.Button == PaperMouseBtn.Left && !DragDrop.IsDragging && !DragDrop.IsDropFrame) ChooseTexture();
    }

    private void AtlasDropZone(Paper paper, TerrainTilemap map, float width, float height)
    {
        var payload = DragDrop.Payload as AssetDragPayload;
        bool dragging = payload != null && (DragDrop.IsDragging || DragDrop.IsDropFrame);
        bool valid = dragging && payload is { IsMulti: false } && payload.AssetType == typeof(Texture2D) && payload.AssetGuid != Guid.Empty;
        string title = !dragging ? Ui("从 Project 拖入图集到这里", "Drag a texture here from Project")
            : valid ? Ui("在这里松开，导入图集", "Release to import atlas")
            : Ui("请拖入一张完整的纹理", "Drop a single texture");
        float w = Math.Max(1, width - 16), h = Math.Max(1, height - 8);
        using (paper.Box("tile_drop").Size(w, h).Margin(8, 8, 0, 8).Clip().Rounded(7)
            .BorderColor(dragging && !valid ? EditorTheme.BorderStrong : EditorTheme.Purple400).BorderWidth(valid ? 2 : 1)
            .BackgroundColor(valid ? EditorTheme.Selected : EditorTheme.Glass)
            .ChildTop(Math.Max(0, (h - 148) / 2)).OnClick(ChooseFromZone).Enter())
        {
            bool over = paper.IsParentHovered;
            if (dragging && over && DragDrop.IsDragging)
                DragDrop.SetVisualMode(paper, valid ? DragVisualMode.Link : DragVisualMode.Rejected);
            if (valid && over && DragDrop.IsDropFrameFor(paper))
            {
                DragDrop.EndDrag();
                Drop(map, payload!.AssetGuid);
            }

            paper.Box("tile_image").Size(w, 43).IsNotInteractable()
                .Text(EditorTheme.FontIconSolid == null ? "+" : EditorIcons.Images, EditorTheme.FontIconSolid ?? EditorTheme.DefaultFont!)
                .FontSize(29).TextColor(EditorTheme.Purple400).Alignment(TextAlignment.MiddleCenter);
            paper.Box("tile_instruction").Size(w, 30).IsNotInteractable()
                .Text(title, EditorTheme.DefaultBoldFont ?? EditorTheme.DefaultFont!)
                .FontSize(16).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
            string hint = dragging && !valid ? Ui("请选原图，不要选展开后的小图块", "Choose the source image, not a sprite")
                : Ui("拖入 PNG 后自动识别切片，也可手动调整", "PNG tiles are sliced automatically. You can adjust the size.");
            paper.Box("tile_help").Size(w, 26).IsNotInteractable()
                .Text(hint, EditorTheme.DefaultFont!).FontSize(12)
                .TextColor(EditorTheme.Ink300).Alignment(TextAlignment.MiddleCenter);
            if (!dragging)
            {
                using (paper.Row("tile_pick_row").IsNotInteractable().Width(w).Height(46).ChildLeft(Math.Max(0, (w - 132) / 2)).ChildTop(12).Enter())
                    paper.Box("tile_pick").Size(132, 30).Rounded(5).IsNotInteractable()
                        .BackgroundColor(EditorTheme.Selected).Text(Ui("选择图集…", "Choose atlas..."), EditorTheme.DefaultFont!)
                        .FontSize(13).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
            }
        }
    }

    private void Palette(Paper paper, TerrainTilemap map, float width, float height)
    {
        int size = (int)(width - 12) / map.AtlasColumns;
        if (_expanded) size = Math.Min(size, (int)(height - 8) / map.AtlasRows);
        _thumb = _atlas ? Math.Clamp(size, _expanded ? 14 : 22, 40) : 42;
        _stride = _atlas ? _thumb : 118;
        _palettePage = new Float2((width - 12) / _stride, (height - 8) / _thumb);
        _perRow = Math.Max(1, (int)_palettePage.X);
        ClampScroll(map);
        using (paper.Row("tile_source").Width(width).Height(31).ChildLeft(7).RowBetween(5).Enter())
        {
            Button(paper, "tile_terrains", Ui("自动地形", "Terrains"), 75, Ui("按周围的地形自动接边", "Automatic terrain connections"), ShowTerrains, !_atlas);
            Button(paper, "tile_atlas", Ui("图块", "Atlas"), 58, Ui("选择固定图块或拖选一组", "Fixed tiles and stamps"), ShowAtlas, _atlas);
            if (_atlas)
            {
                if (!map.Atlas.IsExplicitNull) Button(paper, "tile_slice", Ui("切片…", "Slice..."), 56, Ui("更改每格尺寸", "Change tile size"), OpenSizes);
                Button(paper, "tile_expand", _expanded ? Ui("画板", "Board") : Ui("展开", "Expand"), 62, "Toggle full palette", Expand);
            }
            if (SuggestGrid(map))
            {
                string sizeLabel = $"{_suggested.cols} × {_suggested.rows}";
                Button(paper, "tile_reslice", Ui("切成 ", "Slice ") + sizeLabel, 112,
                    Ui("当前是 1 × 1，点击重新切片", "Currently 1 × 1. Click to re-slice."), ApplySuggested, true);
            }
            else
            {
                string selection = TileTools.Tool == TileTool.Erase
                    ? Ui($"橡皮 {TileTools.Eraser.Width} × {TileTools.Eraser.Height}", $"Erase {TileTools.Eraser.Width} × {TileTools.Eraser.Height}")
                    : TileTools.Width * TileTools.Height > 1 ? $"{TileTools.Width} × {TileTools.Height}"
                    : TileTools.Value < 0 ? $"Tile {~TileTools.Value}" : $"ID {TileTools.Value}";
                string status = _atlas ? $"{selection}   ·   {map.AtlasColumns} × {map.AtlasRows}"
                    : Ui($"{map.CellCount} 格   ·   拖入图集可更换", $"{map.CellCount} cells   ·   Drop to replace atlas");
                paper.Box("tile_status").Size(width - (_atlas ? 292 : 162), 25)
                    .Text(status, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                    .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleRight).Clip();
            }
        }
        paper.Box("tile_palette").Size(width, height).Clip().BackgroundColor(EditorTheme.Toolbar)
            .Cursor(_pan == PanMode.Palette ? PaperCursor.Grabbing : PaperCursor.Default)
            .Tooltip(_atlas ? Ui("左键拖选图块，中键平移，滚轮上下滚动，Shift + 滚轮左右滚动",
                "Drag to select tiles. Middle-drag to pan. Wheel scrolls rows, Shift + wheel scrolls columns.")
                : "Choose a terrain or drop a texture here.")
            .OnClick(PaletteClick).OnDragStart(PaletteStart).OnDragging(PaletteDrag)
            .OnDragEnd(PaletteEnd).OnScroll(ScrollPalette)
            .OnPostLayout((handle, rect) =>
            {
                _paletteId = handle.Data.ID;
                BeginMiddlePan(paper, rect, PanMode.Palette);
                paper.Draw(ref handle, DrawPalette);
            });
    }

    private bool SuggestGrid(TerrainTilemap map)
    {
        if (map.AtlasColumns != 1 || map.AtlasRows != 1 || map.Atlas.IsExplicitNull ||
            map.GetAtlas() is not { IsDisposed: false } texture) return false;
        if (!ReferenceEquals(_checkedTexture, texture))
        {
            _checkedTexture = texture;
            _suggested = Slice((int)texture.Width, (int)texture.Height, TextureSpriteMeta.Load(map.Atlas.AssetID));
        }
        return _suggested != (1, 1);
    }

    private void ApplySuggested()
    {
        if (_map is not { IsDisposed: false } map || !ReferenceEquals(map.GetAtlas(), _checkedTexture)) return;
        Drop(map, map.Atlas.AssetID);
    }

    private void ShowTerrains() => Source(false);
    private void ShowAtlas() => Source(true);
    private void OpenSizes() => ContextMenu.ShowAtPointer(SizesMenu);
    private void Expand() { _expanded = !_expanded; _paletteScroll = default; }

    private void Source(bool atlas)
    {
        _atlas = atlas;
        _expanded = false;
        _paletteScroll = default;
        _selecting = false;
    }

    private void ClampScroll(TerrainTilemap map)
    {
        int rows = _atlas ? map.AtlasRows : (map.Brushes.Count + _perRow - 1) / _perRow;
        _paletteScroll.X = Math.Clamp(_paletteScroll.X, 0, _atlas ? Math.Max(0, map.AtlasColumns - _palettePage.X) : 0);
        _paletteScroll.Y = Math.Clamp(_paletteScroll.Y, 0, Math.Max(0, rows - _palettePage.Y));
    }

    private void ScrollPalette(ScrollEvent e)
    {
        if (_map is null || _pan != PanMode.None) return;
        int delta = e.Delta > 0 ? -1 : 1;
        if (_atlas && Input.IsShiftPressed) _paletteScroll.X += delta;
        else _paletteScroll.Y += delta;
        ClampScroll(_map);
        e.StopPropagation();
    }

    private (int x, int y) At(Float2 p) => (Math.Max(0, (int)(_paletteScroll.X + (p.X - 6) / _stride)),
        Math.Max(0, (int)(_paletteScroll.Y + (p.Y - 4) / _thumb)));

    private void PaletteClick(ClickEvent e)
    {
        if (_pan != PanMode.None || _map is not { IsDisposed: false } || e.Button != PaperMouseBtn.Left) return;
        var (x, y) = At(e.RelativePosition);
        if (_atlas ? x >= _map.AtlasColumns || y >= _map.AtlasRows : x >= _perRow || y * _perRow + x >= _map.Brushes.Count) return;
        Activate(_map);
        if (_atlas) TileTools.Atlas(_map, x, y, x, y);
        else TileTools.Terrain(_map.Brushes[y * _perRow + x]?.Id ?? 0);
    }

    private void PaletteStart(DragEvent e)
    {
        if (_pan != PanMode.None || !_atlas || _map is not { IsDisposed: false }) return;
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
        var selection = TileTools.PaletteSelection;
        int startX = _selecting ? Math.Min(_from.x, _to.x) : selection.X;
        int startY = _selecting ? Math.Min(_from.y, _to.y) : selection.Y;
        int endX = _selecting ? Math.Max(_from.x, _to.x) : startX + selection.Width - 1;
        int endY = _selecting ? Math.Max(_from.y, _to.y) : startY + selection.Height - 1;
        var (left, top) = At(default);
        var (right, bottom) = At(r.Size);
        right = Math.Min(right, (_atlas ? map.AtlasColumns : _perRow) - 1);
        bottom = Math.Min(bottom, _atlas ? map.AtlasRows - 1 : (map.Brushes.Count - 1) / _perRow);
        for (int row = top; row <= bottom; row++)
            for (int col = left; col <= right; col++)
            {
                int i = row * (_atlas ? map.AtlasColumns : _perRow) + col;
                if (!_atlas && i >= map.Brushes.Count) return;
                float x = r.Min.X + 6 + (col - _paletteScroll.X) * _stride;
                float y = r.Min.Y + 4 + (row - _paletteScroll.Y) * _thumb;
                bool selected = _atlas ? startX >= 0 && col >= startX && col <= endX && row >= startY && row <= endY
                    : TileTools.Tool != TileTool.Erase && map.Brushes[i]?.Id == TileTools.Value && TileTools.Width * TileTools.Height == 1;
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
        if (map.IsDisposed || Application.IsPlaying || !ReferenceEquals(map.GameObject.Scene, Scene.Current)) return;
        var asset = new AssetRef<Texture2D>(id);
        asset.EnsureLoaded();
        if (asset.Res is not { IsDisposed: false } texture) { TileTools.Hint = "Texture not ready. Try again."; return; }
        var (cols, rows) = Slice((int)texture.Width, (int)texture.Height, TextureSpriteMeta.Load(id));
        if (id == map.Atlas.AssetID)
        {
            if (map.AtlasColumns == cols && map.AtlasRows == rows) { Activate(map); Source(true); return; }
            if (map.CellCount == 0) SetAtlas(map, asset, cols, rows);
            else ContextMenu.ShowAtPointer(menu => menu.Item(Ui($"重新切片为 {cols} × {rows}", $"Re-slice to {cols} × {rows}"),
                () => SetAtlas(map, asset, cols, rows)));
            return;
        }
        if (map.CellCount == 0) SetAtlas(map, asset, cols, rows);
        else ContextMenu.ShowAtPointer(menu =>
        {
            menu.Item(Ui("在新图层中使用", "Add texture on a new layer"), () =>
            {
                NewLayer();
                if (Selection.ActiveObject is GameObject go && go.GetComponent<TerrainTilemap>() is { } layer)
                    SetAtlas(layer, asset, cols, rows, created: true);
            });
            menu.Item(Ui("替换当前图集 · ", "Replace atlas on ") + map.GameObject.Name, () => SetAtlas(map, asset, cols, rows));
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
        menu.Item(Ui("整张图作为一格 (1 × 1)", "Whole image (1 × 1)"), () => SetAtlas(map, map.Atlas, 1, 1));
        menu.Item(map.CellCount == 0 ? Ui("移除图集", "Remove atlas") : Ui("使用内置示例图集", "Use starter atlas"),
            () => SetAtlas(map, default, 8, 18));
    }

    // Keep only the atlas and grid in history. A full component snapshot would copy
    // every painted cell and coalesce unrelated slice clicks into one property edit.
    private readonly record struct Sheet(AssetRef<Texture2D> Atlas, int Columns, int Rows)
    {
        internal void Apply(TerrainTilemap map)
        {
            map.Atlas = Atlas;
            map.Columns = Columns;
            map.Rows = Rows;
            map.Refresh();
        }

        internal void Restore(Guid id)
        {
            if (Undo.FindComponent(id) is TerrainTilemap map) Apply(map);
        }
    }

    internal static void ChangeSheet(TerrainTilemap map, AssetRef<Texture2D> atlas, int cols, int rows, bool created = false)
    {
        var before = new Sheet(map.Atlas, map.Columns, map.Rows);
        var after = new Sheet(atlas, cols, rows);
        if (before == after) return;
        // RegisterCreatedObject already captures the finished layer at the end of this frame.
        if (!created)
        {
            Guid id = map.Identifier;
            string action = map.Atlas == atlas ? Ui("图集切片", "Slice atlas")
                : atlas.IsExplicitNull ? Ui("移除图集", "Remove atlas")
                : map.Atlas.IsExplicitNull ? Ui("导入图集", "Assign atlas") : Ui("替换图集", "Replace atlas");
            Undo.RegisterAction(action, () => before.Restore(id), () => after.Restore(id));
        }
        after.Apply(map);
        EditorSceneManager.MarkDirty();
    }

    private void SetAtlas(TerrainTilemap map, AssetRef<Texture2D> atlas, int cols, int rows, bool created = false)
    {
        if (map.IsDisposed || Application.IsPlaying || !ReferenceEquals(map.GameObject.Scene, Scene.Current)) return;
        Activate(map);
        ChangeSheet(map, atlas, cols, rows, created);
        TileTools.SelectLayer(map);
        Source(!atlas.IsExplicitNull);
        if (_atlas) TileTools.Atlas(map, 0, 0, 0, 0);
        else TileTools.Terrain(map.Brushes.Count > 0 ? map.Brushes[0]?.Id ?? 1 : 1);
    }
}
