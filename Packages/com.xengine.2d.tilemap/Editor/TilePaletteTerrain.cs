// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

public sealed partial class TerrainPainter
{
    private TerrainMode _template = TerrainMode.Sides;

    private static int TemplateSize(TerrainMode mode) => mode switch
    {
        TerrainMode.Single => 1,
        TerrainMode.SidesAndCorners => 47,
        _ => 16
    };

    private static string TemplateLabel(TerrainMode mode) => mode switch
    {
        TerrainMode.Single => Ui("单格", "Single"),
        TerrainMode.Sides => Ui("四边 · 16", "Sides · 16"),
        TerrainMode.Corners => Ui("四角 · 16", "Corners · 16"),
        _ => Ui("边角 · 47", "Sides + Corners · 47")
    };

    private void DrawTerrainOptions(Paper paper, Tilemap map, float width)
    {
        Button(paper, "tile_paint_edges", Ui("画接边", "Paint Rules"), 92,
            Ui("直接在图块的边和角上绘制，无需排序", "Paint sides and corners on any atlas tile"), OpenRules);
        Button(paper, "tile_template", TemplateLabel(_template), width < 490 ? 102 : 144,
            Ui("按固定顺序生成地形", "Generate terrain in template order"), TemplateMenu);
        int count = TemplateSize(_template);
        bool ready = HasSelection(map, 1) && FitsTemplate(map, TileTools.PaletteSelection, count);
        if (ready)
        {
            Button(paper, "tile_create_terrain", Ui("创建地形", "Create Terrain"), 124,
                Ui("创建并切换到地形画笔", "Create and select the terrain brush"), CreateTerrain, true);
            if (width >= 500) Caption(paper, "tile_template_target", TerrainScope(map), 107);
        }
        else Caption(paper, "tile_template_help", Ui($"选起点或框选 {count} 格", $"Select start or {count} tiles"), width - (width < 490 ? 220 : 264));
    }

    private void TemplateMenu() => ContextMenu.ShowAtPointer(menu =>
    {
        foreach (TerrainMode mode in Enum.GetValues<TerrainMode>())
            menu.Item(TemplateLabel(mode), () => _template = mode, on: _template == mode);
    });

    private static bool FitsTemplate(Tilemap map, TileArea area, int count)
    {
        if (area.X < 0 || area.Y < 0 || area.Width < 1 || area.Height < 1 ||
            area.X + area.Width > map.AtlasColumns || area.Y + area.Height > map.AtlasRows) return false;
        if (area.Count == 1) return (long)area.Y * map.AtlasColumns + area.X + count <= (long)map.AtlasColumns * map.AtlasRows;
        return area.Count == count || (count == 47 && area.Count == 48);
    }

    // Build the reverse lookup from the runtime's mask ordering so the previews
    // and non-contiguous templates cannot disagree with the terrain brush.
    private static readonly byte[] CornerMasks = BuildCornerMasks();
    private static readonly byte[] DirectionBits = [128, 1, 16, 8, 0, 2, 64, 4, 32];

    private static byte[] BuildCornerMasks()
    {
        var masks = new byte[47];
        for (int raw = 255; raw >= 0; raw--)
            masks[TerrainBrush.Offset(TerrainMode.SidesAndCorners, (Neighbours)raw)] = (byte)raw;
        return masks;
    }

    private static int MaskAt(TerrainMode mode, int offset) => mode switch
    {
        TerrainMode.SidesAndCorners => CornerMasks[offset],
        TerrainMode.Corners => offset << 4,
        _ => offset
    };

    private void DrawTemplate(Canvas canvas, TileArea area, int columns, int col, int row, float x, float y)
    {
        int dx = col - area.X, dy = row - area.Y;
        if (area.Count > 1 && ((uint)dx >= area.Width || (uint)dy >= area.Height)) return;
        int offset = dy * (area.Count == 1 ? columns : area.Width) + dx;
        if ((uint)offset >= TemplateSize(_template)) return;
        int mask = MaskAt(_template, offset);
        int step = Math.Clamp((_thumb - 4) / 3, 3, 6);
        x += 2;
        y += _thumb - 3 * step - 2;
        canvas.RectFilled(x, y, step * 3, step * 3, new Color32(15, 21, 30, 214));
        for (int i = 0; i < 9; i++)
            if (i == 4 || (mask & DirectionBits[i]) != 0)
                canvas.RectFilled(x + (i % 3) * step, y + (i / 3) * step, step - 1, step - 1,
                    i == 4 ? White : new Color32(53, 201, 243, 255));
    }

    internal static TerrainBrush? MakeTerrain(Tilemap map, TileArea area, TerrainMode mode)
    {
        int count = TemplateSize(mode);
        if (!FitsTemplate(map, area, count)) return null;
        int first = area.Y * map.AtlasColumns + area.X;
        int id = 1;
        foreach (var brush in map.ActiveBrushes)
            if (brush != null && brush.Id >= id && brush.Id < int.MaxValue) id = brush.Id + 1;
        var result = new TerrainBrush { Name = $"Terrain {id}", Id = id, FirstTile = first, Mode = mode };
        if (area.Count == 1 || area.Height == 1 || area.Width == map.AtlasColumns) return result;

        // A 4 x 4 block can sit anywhere on a wider sheet. Only generate
        // overrides for rows whose indices skip over unrelated columns.
        for (int offset = 0; offset < count; offset++)
        {
            int raw = MaskAt(mode, offset);
            int tile = first + offset / area.Width * map.AtlasColumns + offset % area.Width;
            if (tile == first + offset) continue;
            int sides = raw & 15;
            int relevant = mode switch
            {
                TerrainMode.Sides => 15,
                TerrainMode.Corners => 240,
                _ => 15 | ((sides & ((sides >> 1) | (sides << 3))) << 4)
            };
            result.Rules.Add(new TerrainRule { Tile = tile, Required = (Neighbours)(raw & relevant),
                Forbidden = (Neighbours)(~raw & relevant) });
        }
        return result;
    }

    private void CreateTerrain()
    {
        if (_map is not { } map || !Editable(map) || !HasSelection(map, 1) ||
            MakeTerrain(map, TileTools.PaletteSelection, _template) is not { } brush) return;
        if (map.TileSet.IsExplicitNull)
        {
            Undo.Snapshot(map);
            map.Brushes.Add(brush);
            map.Refresh();
            EditorSceneManager.MarkDirty();
        }
        else
        {
            if (map.TileSet.Res is not { } set || !CanEdit(set)) return;
            var target = map.TileSet;
            EditTerrain(target, brush, true);
            Undo.RegisterAction(Ui("创建地形", "Create Terrain"), () => EditTerrain(target, brush, false),
                () => EditTerrain(target, brush, true));
        }
        SelectTerrain(map, brush);
    }

    private static string TerrainScope(Tilemap map) =>
        map.TileSet.IsExplicitNull ? Ui("当前层", "Layer") : Ui("共享 TileSet", "Shared TileSet");

    private void SelectTerrain(Tilemap map, TerrainBrush brush)
    {
        Activate(map);
        Source(false);
        TileTools.Choose(TileTool.Paint);
        TileTools.Terrain(brush.Id);
        _paletteScroll.Y = Math.Max(0, map.ActiveBrushes.IndexOf(brush) / Math.Max(1, (int)(_extent.X - 12) / 118));
        TileTools.Hint = Ui($"已选中 {brush.Name}，可直接绘制", $"{brush.Name} is ready to paint.");
    }

    private static void EditTerrain(AssetRef<TileSet> target, TerrainBrush brush, bool add)
    {
        target.EnsureLoaded();
        if (target.Res is not { } set || !CanEdit(set)) return;
        if (add) set.Brushes.Add(brush);
        else set.Brushes.RemoveAll(item => item?.Id == brush.Id);
        SaveShared(set);
    }
}
