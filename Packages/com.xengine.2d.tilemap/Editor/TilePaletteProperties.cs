// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

public sealed partial class TerrainPainter
{
    private bool PropertyMode => _atlas && _panel is Panel.Cost or Panel.Collision or Panel.Occlusion;
    private TileOcclusion _occlusion = TileOcclusion.FullCell;
    private bool _paintingProperties;
    private readonly HashSet<int> _painted = [];
    private readonly Dictionary<int, TileCollisionShape> _shapes = [];
    private readonly Dictionary<float, string> _costLabels = [];
    private TileCollisionShape _shape = TileCollisionShape.Empty;
    private float _cost;
    private TileSet? _overlaySet;
    private bool _hasCollider;

    private void DrawPropertyOptions(Paper paper, Tilemap map, float width)
    {
        if (_panel == Panel.Collision)
        {
            if (map.GetComponent<TilemapCollider2D>() == null)
            {
                Button(paper, "tile_add_collider", "+ Tilemap Collider 2D", 176,
                    Ui("为当前层添加碰撞体", "Add a collider to this layer"), AddCollider);
                Caption(paper, "tile_solid", Ui("默认整格碰撞", "Solid cells by default"), width - 200);
                return;
            }
            Caption(paper, "tile_local", Ui("当前层", "Layer"), 59);
            Button(paper, "tile_shape", ShapeName(_shape), 117, Ui("碰撞形状", "Collider Type"), ShapeMenu);
        }
        else
        {
            if (map.TileSet.Res == null)
            {
                if (map.TileSet.IsExplicitNull)
                    Button(paper, "tile_save_set", Ui("从本层创建 TileSet", "Create TileSet from layer"), 205,
                        Ui("保存现有图集和地形", "Save the current atlas and terrains"), SaveSet);
                else Caption(paper, "tile_no_set", Ui("TileSet 尚未加载", "TileSet is not loaded."), width - 20);
                return;
            }
            Caption(paper, "tile_shared", Ui("共享 TileSet", "Shared TileSet"), 105);
            if (_panel == Panel.Occlusion)
            {
                Button(paper, "tile_shadow_mode", OcclusionName(_occlusion), 119,
                    Ui("光线遮挡", "Light Occlusion"), OcclusionMenu);
                if (map.GetComponent<TilemapShadowCaster2D>() is null)
                    Button(paper, "tile_shadow_add", Ui("+ 投影", "+ Caster"), 76,
                        Ui("为本层启用光线遮挡", "Enable shadows on this layer"), AddCaster);
            }
            else
            {
                Origami.NumericField<float>(paper, "tile_move_cost", _cost, SetMoveCost).Width(58).Show();
                Button(paper, "tile_block", Ui("禁行", "Block"), 51, "0", Block, _cost == 0);
                Button(paper, "tile_normal", Ui("普通", "Normal"), 59, "1", Normal, _cost == 1);
            }
        }
        if (HasSelection(map, 1))
            Button(paper, "tile_apply", Ui("应用选区", width < 470 ? "Apply" : "Apply Selection"), Math.Min(127, width - 317),
                Ui("应用到切换属性前的蓝框选区", "Apply to the outlined atlas selection"), ApplySelection);
    }

    private void SaveSet()
    {
        if (_map is not { } map || !Editable(map)) return;
        var selected = TileTools.PaletteSelection;
        TilemapInspector.SaveTileSet(map);
        if (map.TileSet.Res == null) return;
        Activate(map);
        if (selected.X >= 0)
            TileTools.Atlas(map, selected.X, selected.Y, selected.X + selected.Width - 1, selected.Y + selected.Height - 1);
    }

    private void AddCollider()
    {
        if (_map is { } map && Editable(map) && map.GetComponent<TilemapCollider2D>() == null)
            GameObjectInspector.AddComponentWithUndo(map.GameObject, typeof(TilemapCollider2D));
    }

    private void AddCaster()
    {
        if (_map is { } map && Editable(map) && map.GetComponent<TilemapShadowCaster2D>() is null)
            GameObjectInspector.AddComponentWithUndo(map.GameObject, typeof(TilemapShadowCaster2D));
    }

    private static string OcclusionName(TileOcclusion mode) => mode switch
    {
        TileOcclusion.FullCell => Ui("整格", "Full Cell"),
        TileOcclusion.FromCollision => Ui("复用碰撞", "From Collision"),
        TileOcclusion.CustomPolygon => Ui("自定义多边形", "Polygon"),
        _ => Ui("不遮挡", "None")
    };

    private void OcclusionMenu() => ContextMenu.ShowAtPointer(menu =>
    {
        foreach (var mode in Enum.GetValues<TileOcclusion>())
            menu.Item(OcclusionName(mode), () => _occlusion = mode, on: _occlusion == mode);
    });

    private readonly record struct OcclusionEdit(int Index, TileOcclusion? Before, Float2[]? Points);

    internal static void PaintOcclusion(TileSet set, HashSet<int> indices, TileOcclusion mode)
    {
        if (!CanEdit(set)) return;
        var edits = new List<OcclusionEdit>(indices.Count);
        foreach (int index in indices)
        {
            var tile = set.GetTileData(index);
            if ((tile?.Occlusion ?? TileOcclusion.None) != mode) edits.Add(new(index, tile?.Occlusion, tile?.OcclusionPoints));
        }
        if (edits.Count == 0) return;
        var target = (AssetRef<TileSet>)set;
        Apply(mode);
        Undo.RegisterAction(Ui("绘制光线遮挡", "Paint Light Occlusion"), () => Apply(null), () => Apply(mode));

        void Apply(TileOcclusion? after)
        {
            target.EnsureLoaded();
            if (target.Res is not { } current || !CanEdit(current)) return;
            HashSet<int>? remove = null;
            foreach (var edit in edits)
            {
                if ((after ?? edit.Before) is not { } value) { (remove ??= []).Add(edit.Index); continue; }
                var tile = current.GetTileData(edit.Index);
                if (tile == null) current.Tiles.Add(tile = new TileData { Index = edit.Index });
                tile.Occlusion = value;
                tile.OcclusionPoints = edit.Points;
                if (after == TileOcclusion.CustomPolygon)
                    tile.OcclusionPoints ??= [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
            }
            if (remove != null) current.Tiles.RemoveAll(item => item != null && remove.Contains(item.Index));
            SaveShared(current);
        }
    }

    private void SetMoveCost(float value)
    {
        if (float.IsFinite(value) && value >= 0) _cost = value;
    }

    private void Block() => _cost = 0;
    private void Normal() => _cost = 1;

    private static string ShapeName(TileCollisionShape shape) => shape switch
    {
        TileCollisionShape.Empty => Ui("无碰撞", "None"),
        TileCollisionShape.FullCell => Ui("整格", "Grid"),
        TileCollisionShape.SlopeUpRight => Ui("右上斜坡", "Slope Right"),
        TileCollisionShape.SlopeUpLeft => Ui("左上斜坡", "Slope Left"),
        _ => Ui("自定义多边形", "Polygon")
    };

    private void ShapeMenu() => ContextMenu.ShowAtPointer(menu =>
    {
        foreach (var shape in Enum.GetValues<TileCollisionShape>())
            if (shape != TileCollisionShape.Polygon)
                menu.Item(ShapeName(shape), () => _shape = shape, on: _shape == shape);
    });

    private void SampleProperty(Tilemap map, int index)
    {
        if (_panel == Panel.Occlusion) _occlusion = map.TileSet.Res?.GetTileData(index)?.Occlusion ?? TileOcclusion.None;
        else if (_panel == Panel.Cost) _cost = map.TileSet.Res?.GetTileData(index)?.MoveCost ?? 1;
        else
        {
            PrepareOverlay(map);
            var shape = _shapes.GetValueOrDefault(index, TileCollisionShape.FullCell);
            if (shape == TileCollisionShape.Polygon)
            {
                TileTools.Hint = Ui("自定义多边形请在 Tilemap Collider 2D 中编辑", "Edit custom polygons in Tilemap Collider 2D.");
                return;
            }
            _shape = shape;
        }
        TileTools.Hint = "";
    }

    private void PrepareOverlay(Tilemap map)
    {
        _overlaySet = map.TileSet.Res;
        if (_panel != Panel.Collision) return;
        _shapes.Clear();
        var collider = map.GetComponent<TilemapCollider2D>();
        _hasCollider = collider != null;
        if (collider == null) return;
        foreach (int id in collider.PassableTiles) _shapes[id] = TileCollisionShape.Empty;
        Add(collider.Rules);
        if (_overlaySet != null) Add(_overlaySet.CollisionRules);

        void Add(List<TileCollisionRule> rules)
        {
            foreach (var rule in rules)
                if (rule is { Source: TileCollisionSource.AtlasTile }) _shapes.TryAdd(rule.Id, rule.Shape);
        }
    }

    private void DrawOverlay(Canvas canvas, int index, float x, float y)
    {
        bool pending = _paintingProperties && _painted.Contains(index);
        string label;
        bool blocked;
        if (_panel == Panel.Occlusion)
        {
            if (_overlaySet is null) return;
            var mode = pending ? _occlusion : _overlaySet.GetTileData(index)?.Occlusion ?? TileOcclusion.None;
            blocked = mode != TileOcclusion.None;
            label = mode switch { TileOcclusion.FullCell => "#", TileOcclusion.FromCollision => "C", TileOcclusion.CustomPolygon => "P", _ => "-" };
        }
        else if (_panel == Panel.Cost)
        {
            if (_overlaySet == null) return;
            float cost = pending ? _cost : _overlaySet.GetTileData(index)?.MoveCost ?? 1;
            blocked = cost == 0;
            if (!_costLabels.TryGetValue(cost, out label!))
            {
                if (_costLabels.Count > 512) _costLabels.Clear();
                _costLabels[cost] = label = blocked ? "X" : cost.ToString("G3");
            }
        }
        else
        {
            if (!_hasCollider) return;
            var shape = pending ? _shape : _shapes.GetValueOrDefault(index, TileCollisionShape.FullCell);
            blocked = shape != TileCollisionShape.Empty;
            label = shape switch
            {
                TileCollisionShape.SlopeUpLeft => @"\",
                TileCollisionShape.SlopeUpRight => "/",
                TileCollisionShape.Empty => "-",
                TileCollisionShape.Polygon => "P",
                _ => "#"
            };
        }
        float height = Math.Min(15, _thumb - 3);
        float top = y + _thumb - height - 2;
        canvas.RectFilled(x + 2, top, _thumb - 4, height, pending ? new Color32(19, 122, 201, 240)
            : blocked ? new Color32(158, 44, 40, 200) : new Color32(18, 92, 72, 195));
        canvas.DrawText(label, x + 3, top + 1, White, Math.Min(11, Math.Min(height - 1, (_thumb - 6) * 1.6f / label.Length)), EditorTheme.DefaultFont!);
    }

    // Fill gaps between pointer events. No data changes until release, so a stroke
    // is one undo entry and losing the target halfway cannot modify another layer.
    private void TraceProperties((int x, int y) a, (int x, int y) b, int columns)
    {
        int steps = Math.Max(Math.Abs(a.x - b.x), Math.Abs(a.y - b.y));
        _painted.Add(a.y * columns + a.x);
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps;
            int x = a.x + (int)MathF.Round((b.x - a.x) * t);
            int y = a.y + (int)MathF.Round((b.y - a.y) * t);
            _painted.Add(y * columns + x);
        }
    }

    private void ApplySelection()
    {
        if (_map is not { } map || !HasSelection(map, 1)) return;
        var area = TileTools.PaletteSelection;
        _painted.Clear();
        for (int y = 0; y < area.Height; y++)
            for (int x = 0; x < area.Width; x++)
                _painted.Add((area.Y + y) * map.AtlasColumns + area.X + x);
        CommitProperties();
    }

    private void CommitProperties()
    {
        if (_map is not { } map || !Editable(map) || !PropertyMode) return;
        TileTools.Hint = "";
        if (_panel == Panel.Occlusion && map.TileSet.Res is { } shared && CanEdit(shared) && _painted.Count != 0)
        {
            if (_occlusion != TileOcclusion.None) AddCaster();
            PaintOcclusion(shared, _painted, _occlusion);
        }
        if (_panel == Panel.Cost && map.TileSet.Res is { } set) PaintCosts(set, _painted, _cost);
        if (_panel == Panel.Collision && map.GetComponent<TilemapCollider2D>() is { } collider)
            PaintCollision(collider, _painted, _shape);
        _painted.Clear();
    }

    internal static void PaintCollision(TilemapCollider2D collider, HashSet<int> indices, TileCollisionShape shape)
    {
        if (collider.IsDisposed || Application.IsPlaying || indices.Count == 0) return;
        var existing = new Dictionary<int, TileCollisionRule>();
        foreach (var rule in collider.Rules)
            if (rule is { Source: TileCollisionSource.AtlasTile }) existing.TryAdd(rule.Id, rule);
        Undo.Snapshot(collider);
        collider.PassableTiles.RemoveAll(indices.Contains);
        foreach (int index in indices)
        {
            if (!existing.TryGetValue(index, out var rule))
            {
                rule = new TileCollisionRule { Source = TileCollisionSource.AtlasTile, Id = index };
                collider.Rules.Add(rule);
            }
            rule.Shape = shape;
        }
        collider.Refresh();
        EditorSceneManager.MarkDirty();
    }

    // Hold only the changed costs, never a serialized copy of the entire sheet.
    private readonly record struct CostEdit(int Index, float? Previous);

    internal static void PaintCosts(TileSet set, HashSet<int> indices, float cost)
    {
        if (!float.IsFinite(cost) || cost < 0 || !CanEdit(set)) return;
        var edits = new List<CostEdit>(indices.Count);
        foreach (int index in indices)
        {
            float? old = set.GetTileData(index)?.MoveCost;
            if ((old ?? 1) != cost) edits.Add(new(index, old));
        }
        if (edits.Count == 0) return;
        var target = (AssetRef<TileSet>)set;
        ApplyCosts(target, edits, cost);
        Undo.RegisterAction(Ui("绘制通行代价", "Paint Move Cost"),
            () => ApplyCosts(target, edits, null), () => ApplyCosts(target, edits, cost));
    }

    private static void ApplyCosts(AssetRef<TileSet> target, List<CostEdit> edits, float? cost)
    {
        target.EnsureLoaded();
        if (target.Res is not { } set || !CanEdit(set)) return;
        HashSet<int>? remove = null;
        foreach (var edit in edits)
        {
            if ((cost ?? edit.Previous) is not { } value) (remove ??= []).Add(edit.Index);
            else if (set.GetTileData(edit.Index) is { } data) data.MoveCost = value;
            else set.Tiles.Add(new TileData { Index = edit.Index, MoveCost = value });
        }
        if (remove != null) set.Tiles.RemoveAll(item => item != null && remove.Contains(item.Index));
        SaveShared(set);
    }

    private static bool CanEdit(TileSet set)
    {
        if (Application.IsPlaying || set.IsDisposed) return false;
        if (set.AssetID == Guid.Empty) return true;
        if (EditorAssetBackend.Instance?.GetEntry(set.AssetID) is not { } entry) return false;
        if (!entry.Path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) return true;
        if (Project.Current is { } project && PackageManager.PeekCached(project) is { } packages)
            foreach (var package in packages)
                if (!package.Mount.ReadOnly && package.Mount.TryResolve(entry.Path, out _)) return true;
        TileTools.Hint = Ui("只读 TileSet，请先复制到 Assets", "Read-only TileSet. Copy it to Assets first.");
        return false;
    }

    private static void SaveShared(TileSet set)
    {
        set.Refresh();
        if (set.AssetID != Guid.Empty) EditorAssetBackend.Instance?.SaveAsset(set);
    }
}
