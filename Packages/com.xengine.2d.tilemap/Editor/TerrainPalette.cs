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
        var map = _map;
        SelectorModal.Open(Ui("选择图集", "Choose atlas"), typeof(Texture2D), SelectorTabs.Assets, value =>
        {
            if (ReferenceEquals(map, _map) && value is Texture2D { IsDisposed: false } texture &&
                texture.AssetID != Guid.Empty && (map ?? CreateLayer()) is { } target)
                Drop(target, texture.AssetID, created: map == null);
        });
    }

    private void ChooseFromZone(ClickEvent e)
    {
        if (e.Button == PaperMouseBtn.Left && !DragDrop.IsDragging && !DragDrop.IsDropFrame) ChooseTexture();
    }

    private void AtlasDropZone(Paper paper, Tilemap? map, float width, float height)
    {
        var payload = DragDrop.Payload as AssetDragPayload;
        bool dragging = payload != null && (DragDrop.IsDragging || DragDrop.IsDropFrame);
        bool tile = payload?.AssetType != null && typeof(TileBase).IsAssignableFrom(payload.AssetType);
        bool prefab = payload?.AssetType == typeof(PrefabAsset);
        bool sprite = payload?.AssetType == typeof(Sprite);
        bool tileSet = payload?.AssetType == typeof(TileSet);
        bool valid = dragging && payload is { IsMulti: false } && payload.AssetGuid != Guid.Empty &&
            (tile || prefab || sprite || tileSet || ((map == null || map.TileSet.IsExplicitNull) && payload.AssetType == typeof(Texture2D)));
        string title = !dragging ? Ui("拖入图集、Tile、Sprite 或 Prefab", "Drop a texture, Tile, Sprite or Prefab")
            : valid && tileSet ? Ui("松开使用共享 TileSet", "Release to use this TileSet")
            : valid && prefab ? Ui("松开创建 GameObject Tile", "Release to create a GameObject Tile")
            : valid && sprite ? Ui("松开创建 Tile", "Release to create a Tile")
            : valid && tile ? Ui("松开后用此 Tile 绘制", "Release to paint this Tile")
            : valid ? Ui("松开后自动切片", "Release to slice this texture")
            : Ui("请拖入单个资源", "Drop a single supported asset");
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
                if ((map ?? CreateLayer()) is { } target)
                {
                    if (tile || prefab || sprite) UseProjectAsset(target, payload!);
                    else if (tileSet) DropTileSet(target, payload!.AssetGuid, created: map == null);
                    else Drop(target, payload!.AssetGuid, created: map == null);
                }
            }

            paper.Box("tile_image").Size(w, 43).IsNotInteractable()
                .Text(EditorTheme.FontIconSolid == null ? "+" : EditorIcons.Images, EditorTheme.FontIconSolid ?? EditorTheme.DefaultFont!)
                .FontSize(29).TextColor(EditorTheme.Purple400).Alignment(TextAlignment.MiddleCenter);
            paper.Box("tile_instruction").Size(w, 30).IsNotInteractable()
                .Text(title, EditorTheme.DefaultBoldFont ?? EditorTheme.DefaultFont!)
                .FontSize(16).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
            string hint = map == null ? Ui("选择已有图层，或拖入资源自动创建 Grid 和 Tilemap", "Select a layer or drop an asset to create Grid and Tilemap")
                : tileSet ? Ui("图集、地形和通行代价会与其他引用层共享", "Share atlas, terrain and movement costs across layers")
                : valid && (sprite || prefab) ? Ui("资源会保存到 Project 并自动选为画笔", "Save to Project and start painting")
                : valid && tile ? Ui("可直接到 Scene 中绘制", "Paint directly in the Scene")
                : dragging && !valid && !map.TileSet.IsExplicitNull ? Ui("共享图集请在 TileSet 中更换", "Change a shared atlas in TileSet")
                : dragging && !valid ? Ui("支持 Tile、Sprite、Prefab 和纹理", "Tile, Sprite, Prefab or texture")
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

    private void Palette(Paper paper, Tilemap map, float width, float height)
    {
        int size = (int)(width - 12) / map.AtlasColumns;
        if (_expanded) size = Math.Min(size, (int)(height - 8) / map.AtlasRows);
        _thumb = _panel == Panel.Rules ? RuleThumb(height) : _atlas ? Math.Clamp(size, _expanded ? 14 : 22, 40) : 42;
        _stride = _atlas ? _thumb : 118;
        _palettePage = new Float2((width - 12) / _stride, (height - 8) / _thumb);
        _perRow = Math.Max(1, (int)_palettePage.X);
        if (_panel == Panel.Rules && _revealRuleTile)
        {
            _revealRuleTile = false;
            // Keep the atlas selection visible when the tiles are enlarged.
            var tile = TileTools.PaletteSelection;
            if (tile.X >= 0 && tile.Y >= 0)
            {
                _paletteScroll.X = Math.Clamp(_paletteScroll.X, tile.X + 1 - _palettePage.X, tile.X);
                _paletteScroll.Y = Math.Clamp(_paletteScroll.Y, tile.Y + 1 - _palettePage.Y, tile.Y);
            }
        }
        ClampScroll(map);
        using (paper.Row("tile_source").Width(width).Height(31).ChildLeft(7).RowBetween(5).Enter())
        {
            Button(paper, "tile_terrains", Ui("自动地形", "Terrains"), 75, Ui("按周围的地形自动接边", "Automatic terrain connections"), ShowTerrains, !_atlas);
            Button(paper, "tile_atlas", Ui("图块", "Atlas"), 58, Ui("选择固定图块或拖选一组", "Fixed tiles and stamps"), ShowAtlas, _atlas);
            if (_atlas)
            {
                if (map.TileSet.IsExplicitNull && !map.Atlas.IsExplicitNull) Button(paper, "tile_slice", Ui("切片…", "Slice..."), 56, Ui("更改每格尺寸", "Change tile size"), OpenSizes);
                Button(paper, "tile_expand", _expanded ? Ui("画板", "Board") : Ui("展开", "Expand"), 62, "Toggle full palette", Expand);
            }
            if (_panel == Panel.Rules)
            {
                Caption(paper, "tile_rule_scope", TerrainScope(map), 104);
            }
            else if (SuggestGrid(map))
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
                    : TileTools.Asset is { } brush ? brush.Name
                    : TileTools.Value < 0 ? $"Tile {~TileTools.Value}" : $"ID {TileTools.Value}";
                string status = _atlas ? $"{selection}   ·   {map.AtlasColumns} × {map.AtlasRows}"
                    : !map.TileSet.IsExplicitNull ? $"TileSet   ·   {map.CellCount}"
                    : Ui($"{map.CellCount} 格   ·   拖入图集可更换", $"{map.CellCount} cells   ·   Drop to replace atlas");
                paper.Box("tile_status").Size(width - (_atlas ? 292 : 162), 25)
                    .Text(status, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                    .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleRight).Clip();
            }
        }
        paper.Box("tile_palette").Size(width, height).Clip().BackgroundColor(EditorTheme.Toolbar)
            .Cursor(_pan == PanMode.Palette ? PaperCursor.Grabbing : PaperCursor.Default)
            .Tooltip(_panel == Panel.Rules ? RuleHint() : PropertyMode ? Ui("左键拖刷，右键取样，Esc 取消", "Drag to paint. Right-click to sample. Esc cancels.")
                : _atlas ? Ui("左键拖选图块，中键平移，滚轮上下滚动，Shift + 滚轮左右滚动",
                "Drag to select tiles. Middle-drag to pan. Wheel scrolls rows, Shift + wheel scrolls columns.")
                : "Choose a terrain or drop a texture here.")
            .OnClick(PaletteClick).OnRightClick(PaletteMenu).OnDragStart(PaletteStart).OnDragging(PaletteDrag)
            .OnDragEnd(PaletteEnd).OnScroll(ScrollPalette)
            .OnPostLayout((handle, rect) =>
            {
                _paletteId = handle.Data.ID;
                BeginMiddlePan(paper, rect, PanMode.Palette);
                _rulePointer = paper.PointerPos - rect.Min;
                paper.Draw(ref handle, DrawPalette);
            });
    }

    private bool SuggestGrid(Tilemap map)
    {
        if (!map.TileSet.IsExplicitNull || map.AtlasColumns != 1 || map.AtlasRows != 1 || map.Atlas.IsExplicitNull ||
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
        CancelRuleStroke();
        _panel = Panel.None;
        TileTools.Hint = "";
        _atlas = atlas;
        _expanded = false;
        _paletteScroll = default;
        _selecting = false;
    }

    private void ClampScroll(Tilemap map)
    {
        int rows = _atlas ? map.AtlasRows : (map.ActiveBrushes.Count + _perRow - 1) / _perRow;
        _paletteScroll.X = Math.Clamp(_paletteScroll.X, 0, _atlas ? Math.Max(0, map.AtlasColumns - _palettePage.X) : 0);
        _paletteScroll.Y = Math.Clamp(_paletteScroll.Y, 0, Math.Max(0, rows - _palettePage.Y));
    }

    private void ScrollPalette(ScrollEvent e)
    {
        if (_map is null || _pan != PanMode.None || _drawingRules) return;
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
        if (_panel == Panel.Rules) { ClickRule(_map, e.RelativePosition, _eraseRules || Input.IsShiftPressed); return; }
        var (x, y) = At(e.RelativePosition);
        if (_atlas ? x >= _map.AtlasColumns || y >= _map.AtlasRows : x >= _perRow || y * _perRow + x >= _map.ActiveBrushes.Count) return;
        if (PropertyMode)
        {
            _painted.Clear();
            _painted.Add(y * _map.AtlasColumns + x);
            CommitProperties();
            return;
        }
        Activate(_map);
        if (_atlas) TileTools.Atlas(_map, x, y, x, y);
        else TileTools.Terrain(_map.ActiveBrushes[y * _perRow + x]?.Id ?? 0);
    }

    private void PaletteStart(DragEvent e)
    {
        if (_pan != PanMode.None || !_atlas || _map is not { IsDisposed: false }) return;
        if (_panel == Panel.Rules)
        {
            BeginRuleStroke(_map, e.RelativePosition - e.TotalDelta, _eraseRules || Input.IsShiftPressed);
            PaletteDrag(e);
            return;
        }
        _from = At(e.RelativePosition - e.TotalDelta);
        if (_from.x >= _map.AtlasColumns || _from.y >= _map.AtlasRows) return;
        if (PropertyMode)
        {
            _painted.Clear();
            _paintingProperties = true;
            _to = _from;
        }
        else _selecting = true;
        PaletteDrag(e);
    }

    private void PaletteDrag(DragEvent e)
    {
        if (_drawingRules && _map != null) { DragRules(_map, e.RelativePosition); return; }
        if ((!_selecting && !_paintingProperties) || _map is null) return;
        var (x, y) = At(e.RelativePosition);
        var next = (Math.Min(_map.AtlasColumns - 1, x), Math.Min(_map.AtlasRows - 1, y));
        if (_paintingProperties) TraceProperties(_to, next, _map.AtlasColumns);
        _to = next;
    }

    private void PaletteEnd(DragEvent e)
    {
        if (_drawingRules && _map is { IsDisposed: false })
        {
            DragRules(_map, e.RelativePosition);
            CommitRuleStroke(_map);
            return;
        }
        if ((!_selecting && !_paintingProperties) || _map is not { IsDisposed: false }) return;
        PaletteDrag(e);
        if (_paintingProperties)
        {
            _paintingProperties = false;
            CommitProperties();
            return;
        }
        Activate(_map);
        TileTools.Atlas(_map, _from.x, _from.y, _to.x, _to.y);
    }

    private void DrawPalette(Canvas canvas, Rect r)
    {
        if (_map is not { IsDisposed: false } map || map.GetAtlas() is not { IsDisposed: false } texture) return;
        var selection = TileTools.PaletteSelection;
        if (PropertyMode) PrepareOverlay(map);
        if (_panel == Panel.Rules) PrepareRuleOverlay(map);
        bool template = _panel == Panel.Terrain && !_selecting && FitsTemplate(map, selection, TemplateSize(_template));
        int startX = _selecting ? Math.Min(_from.x, _to.x) : selection.X;
        int startY = _selecting ? Math.Min(_from.y, _to.y) : selection.Y;
        int endX = _selecting ? Math.Max(_from.x, _to.x) : startX + selection.Width - 1;
        int endY = _selecting ? Math.Max(_from.y, _to.y) : startY + selection.Height - 1;
        var (left, top) = At(default);
        var (right, bottom) = At(r.Size);
        right = Math.Min(right, (_atlas ? map.AtlasColumns : _perRow) - 1);
        bottom = Math.Min(bottom, _atlas ? map.AtlasRows - 1 : (map.ActiveBrushes.Count - 1) / _perRow);
        for (int row = top; row <= bottom; row++)
            for (int col = left; col <= right; col++)
            {
                int i = row * (_atlas ? map.AtlasColumns : _perRow) + col;
                if (!_atlas && i >= map.ActiveBrushes.Count) return;
                float x = r.Min.X + 6 + (col - _paletteScroll.X) * _stride;
                float y = r.Min.Y + 4 + (row - _paletteScroll.Y) * _thumb;
                bool selected = _atlas ? startX >= 0 && col >= startX && col <= endX && row >= startY && row <= endY
                    : TileTools.Tool != TileTool.Erase && map.ActiveBrushes[i]?.Id == TileTools.Value && TileTools.Width * TileTools.Height == 1;
                if (!_atlas)
                {
                    canvas.RectFilled(x, y, _stride - 4, _thumb, selected ? new Color32(24, 91, 137, 255) : new Color32(54, 57, 63, 255));
                    canvas.SaveState();
                    canvas.IntersectScissor(x + _thumb, y, _stride - _thumb - 6, _thumb);
                    canvas.DrawText(map.ActiveBrushes[i]?.Name ?? "", x + _thumb + 3, y + 13, White, 12, EditorTheme.DefaultFont!);
                    canvas.RestoreState();
                }
                else if (selected && _panel != Panel.Rules) canvas.RectFilled(x, y, _thumb, _thumb, new Color32(105, 195, 255, 255));
                canvas.SetBrushTexture(texture);
                DrawTile(canvas, map, _atlas ? i : map.ActiveBrushes[i]?.FirstTile ?? -1, x + 2, y + 2, _thumb - 4);
                canvas.ClearBrushTexture();
                if (_panel == Panel.Rules) DrawRuleOverlay(canvas, i, x, y);
                else if (PropertyMode) DrawOverlay(canvas, i, x, y);
                else if (template) DrawTemplate(canvas, selection, map.AtlasColumns, col, row, x, y);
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

    private void DropTileSet(Tilemap map, Guid id, bool created)
    {
        if (!Editable(map)) return;
        var asset = new AssetRef<TileSet>(id);
        asset.EnsureLoaded();
        if (asset.Res == null) return;
        if (map.TileSet.AssetID == id || created || (map.CellCount == 0 && map.TileSet.IsExplicitNull))
            Assign(map, created);
        else ContextMenu.ShowAtPointer(menu =>
        {
            menu.Item(Ui("在新图层中使用", "Use on a new layer"), () =>
            {
                if (CreateLayer() is { } layer) Assign(layer, true);
            });
            menu.Item(Ui("替换当前层 TileSet", "Replace TileSet on this layer"), () => Assign(map, false));
        });

        void Assign(Tilemap target, bool isNew)
        {
            if (!Editable(target)) return;
            if (target.TileSet.AssetID != id)
            {
                if (!isNew) Undo.Snapshot(target);
                target.TileSet = asset;
                target.Refresh();
                EditorSceneManager.MarkDirty();
            }
            Activate(target);
            Source(true);
            TileTools.Choose(TileTool.Paint);
            TileTools.Atlas(target, 0, 0, 0, 0);
        }
    }

    private static Texture2D? ResolveTexture(ref AssetRef<Texture2D> atlas)
    {
        if (atlas.IsExplicitNull) return null;
        atlas.EnsureLoaded();
        if (atlas.ResWeak == null) atlas.EnsureLoaded(); // A newly loaded texture may still be uploading.
        return atlas.Res;
    }

    private void Drop(Tilemap map, Guid id, bool created = false)
    {
        if (map.IsDisposed || !map.TileSet.IsExplicitNull || Application.IsPlaying || !ReferenceEquals(map.GameObject.Scene, Scene.Current)) return;
        var asset = new AssetRef<Texture2D>(id);
        if (ResolveTexture(ref asset) is not { IsDisposed: false } texture) { TileTools.Hint = "Texture not ready. Try again."; return; }
        var (cols, rows) = Slice((int)texture.Width, (int)texture.Height, TextureSpriteMeta.Load(id));
        if (id == map.Atlas.AssetID)
        {
            if (map.AtlasColumns == cols && map.TextureRows == rows) { Activate(map); Source(true); return; }
            if (map.CellCount == 0) SetAtlas(map, asset, cols, rows, created);
            else ContextMenu.ShowAtPointer(menu => menu.Item(Ui($"重新切片为 {cols} × {rows}", $"Re-slice to {cols} × {rows}"),
                () => SetAtlas(map, asset, cols, rows)));
            return;
        }
        if (map.CellCount == 0) SetAtlas(map, asset, cols, rows, created);
        else ContextMenu.ShowAtPointer(menu =>
        {
            menu.Item(Ui("在新图层中使用", "Add texture on a new layer"), () =>
            {
                NewLayer();
                if (Selection.ActiveObject is GameObject go && go.GetComponent<Tilemap>() is { } layer)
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

    internal static void ChangeSheet(Tilemap map, AssetRef<Texture2D> atlas, int cols, int rows, bool created = false)
    {
        if (map.TileSet.IsExplicitNull) Propose(map, atlas, cols, rows, created);
    }

    private void SetAtlas(Tilemap map, AssetRef<Texture2D> atlas, int cols, int rows, bool created = false)
    {
        if (map.IsDisposed || !map.TileSet.IsExplicitNull || Application.IsPlaying || !ReferenceEquals(map.GameObject.Scene, Scene.Current)) return;
        Activate(map);
        ChangeSheet(map, atlas, cols, rows, created);
        TileTools.SelectLayer(map);
        Source(!atlas.IsExplicitNull);
        TileTools.Choose(TileTool.Paint);
        if (_atlas) TileTools.Atlas(map, 0, 0, 0, 0);
        else TileTools.Terrain(map.ActiveBrushes.Count > 0 ? map.ActiveBrushes[0]?.Id ?? 1 : 1);
    }
}
