// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

public sealed partial class TerrainPainter
{
    private enum Panel { None, Animation, Collision, Occlusion, Cost, Terrain, Rules, Grid }
    private Panel _panel;
    private float _fps = 8;
    private readonly List<Camera> _cameras = [];

    private static bool Editable(Tilemap map) => !Application.IsPlaying && !map.IsDisposed &&
        ReferenceEquals(map.GameObject.Scene, Scene.Current);

    private void SetPanel(Panel panel)
    {
        Finish();
        if (panel != Panel.Grid && !_atlas) Source(true);
        _panel = panel;
        TileTools.Hint = "";
        if (panel is not (Panel.None or Panel.Grid) && TileTools.Tool != TileTool.Paint) TileTools.Choose(TileTool.Paint);
    }

    private void TogglePanel(Panel panel) => SetPanel(panel == _panel ? Panel.None : panel);

    private void Tab(Paper paper, string id, string text, float width, Panel panel, string help)
    {
        paper.Box(id).Size(width, 25).Rounded(4).Clip()
            .BackgroundColor(_panel == panel || (_panel == Panel.Rules && panel == Panel.Terrain) ? EditorTheme.Selected : EditorTheme.Hover)
            .Text(text, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter)
            .Tooltip(help).OnClick((this, panel), static (state, _) => state.Item1.TogglePanel(state.panel));
    }

    private void PaletteActions(Paper paper, Tilemap map, float width, bool empty = false)
    {
        bool small = width < 610;
        float slot = Math.Min(104, (width - 40) / 7);
        using (paper.Row("tile_actions").Width(width).Height(31).ChildLeft(7).ChildTop(3).RowBetween(4).Enter())
        {
            if (!empty)
            {
                Tab(paper, "tile_animate", Ui("动画砖", small ? "Animate" : "Animated Tile"), slot, Panel.Animation,
                    Ui("框选多格，预览并创建 Animated Tile", "Preview a selection and create an Animated Tile"));
                Tab(paper, "tile_collision", Ui("碰撞", small ? "Collider" : "Collider Type"), slot, Panel.Collision,
                    Ui("在图集上刷当前层的碰撞形状", "Paint collision shapes on this layer"));
                Tab(paper, "tile_occlusion", Ui("遮挡", small ? "Shadow" : "Occlusion"), slot, Panel.Occlusion,
                    Ui("在图集上刷光线遮挡轮廓", "Paint light occlusion in the shared TileSet"));
                Tab(paper, "tile_cost", Ui("通行代价", small ? "Cost" : "Move Cost"), slot, Panel.Cost,
                    Ui("在图集上刷共享 TileSet 的通行代价", "Paint movement costs in the shared TileSet"));
                Tab(paper, "tile_rules", Ui("地形规则", "Terrain"), slot, Panel.Terrain,
                    Ui("直接画接边，或使用固定顺序模板", "Paint connections or use an ordered template"));
            }
            else Caption(paper, "tile_empty_target", map.LayoutGrid?.GameObject.Name ?? map.GameObject.Name, width - 2 * slot - 26);
            Tab(paper, "tile_grid", "Grid", slot, Panel.Grid,
                Ui("编辑共用的网格尺寸和布局", "Edit the shared cell size and layout"));
            bool sorting = map.GetComponent<TilemapRenderer>()?.RenderMode == TilemapRenderer.Mode.Individual;
            Button(paper, "tile_sort", "Y Sort", slot, Ui("当前层用 Individual 模式，并设置相机 Y 排序轴。会影响相机下所有透明物体。",
                "Set this layer to Individual and use Y sorting for all transparent objects on the camera."),
                ToggleYSort, sorting);
        }
        if (_panel == Panel.None) return;
        using var row = paper.Row("tile_options").Width(width).Height(31).ChildLeft(7).RowBetween(5).Enter();
        switch (_panel)
        {
            case Panel.Animation:
                DrawAnimation(paper, map, width);
                break;
            case Panel.Collision:
            case Panel.Occlusion:
            case Panel.Cost:
                DrawPropertyOptions(paper, map, width);
                break;
            case Panel.Rules:
                DrawRuleOptions(paper, map, width);
                break;
            case Panel.Terrain:
                DrawTerrainOptions(paper, map, width);
                break;
            case Panel.Grid:
                DrawGrid(paper, map, width);
                break;
        }
    }

    private string PanelHint() => _panel switch
    {
        Panel.Rules => RuleHint(),
        Panel.Animation => Ui("框选多格，按从左到右、从上到下的顺序播放", "Drag over frames. Playback runs left to right, then top to bottom."),
        Panel.Occlusion => Ui("左键绘制，右键取样。多边形顶点在 TileSet 的 Occlusion Points 中编辑。", "Paint or right-click to sample. Edit polygon vertices in TileSet / Occlusion Points."),
        Panel.Cost => Ui("在图集上点选或拖刷。0 禁行，1 普通。共享 TileSet 自动保存", "Paint the atlas. 0 blocks, 1 is normal. Changes save to the shared TileSet."),
        Panel.Collision => Ui("在图集上点选或拖刷，右键取样。只修改当前层的碰撞", "Paint the atlas. Right-click to sample. Collision changes affect only this layer."),
        Panel.Grid => Ui("共享此 Grid 的图层会一起更新。贴图和图集切片保持不变", "Changes affect all layers of this Grid. Atlas slicing stays unchanged."),
        _ => Ui("选起点或框选图块。白点是当前格，蓝点是需要相连的邻格", "Select the first tile or a block. White marks the tile, blue marks connected neighbors.")
    };

    private static void Caption(Paper paper, string id, string text, float width)
    {
        paper.Box(id).Size(width, 25).Clip().Text(text, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
    }

    private void PaletteMenu(ClickEvent e)
    {
        if (_pan != PanMode.None || !_atlas || _map is not { IsDisposed: false } map) return;
        if (_panel == Panel.Rules) { ClickRule(map, e.RelativePosition, erase: true); return; }
        var (x, y) = At(e.RelativePosition);
        if (x >= map.AtlasColumns || y >= map.AtlasRows) return;
        if (PropertyMode) { SampleProperty(map, y * map.AtlasColumns + x); return; }
        TileTools.Choose(TileTool.Paint);
        var area = TileTools.PaletteSelection;
        if (area.X < 0 || x < area.X || x >= area.X + area.Width || y < area.Y || y >= area.Y + area.Height)
            TileTools.Atlas(map, x, y, x, y);
        ContextMenu.ShowAtPointer(menu =>
        {
            menu.Item(Ui("创建 Animated Tile", "Create Animated Tile"), CreateAnimation, enabled: HasSelection(map, 2));
            menu.Item(Ui("预览动画…", "Preview Animation..."), () => SetPanel(Panel.Animation));
            menu.Item(Ui("画接边…", "Paint Terrain Rules..."), OpenRules);
            menu.Item(Ui("创建自动地形…", "Create Terrain..."), () => SetPanel(Panel.Terrain));
            menu.Separator();
            menu.Item(Ui("绘制碰撞…", "Paint Collider Type..."), () => SetPanel(Panel.Collision));
            menu.Item(Ui("绘制光线遮挡…", "Paint Light Occlusion..."), () => SetPanel(Panel.Occlusion));
            menu.Item(Ui("绘制通行代价…", "Paint Move Cost..."), () => SetPanel(Panel.Cost));
        });
    }

    private static bool HasSelection(Tilemap map, int count)
    {
        var a = TileTools.PaletteSelection;
        return a.X >= 0 && a.Y >= 0 && a.Count >= count && a.Count <= 4096 &&
            a.X + a.Width <= map.AtlasColumns && a.Y + a.Height <= map.AtlasRows;
    }

    private void DrawAnimation(Paper paper, Tilemap map, float width)
    {
        bool ready = HasSelection(map, 2);
        paper.Box("tile_film").Size(25, 25).Clip().BackgroundColor(EditorTheme.Toolbar)
            .OnPostLayout((handle, _) => paper.Draw(ref handle, DrawFrame));
        Caption(paper, "tile_frames", ready ? Ui($"{TileTools.PaletteSelection.Count} 帧", $"{TileTools.PaletteSelection.Count} frames")
            : Ui("框选至少两格", "Select 2+ tiles"), 94);
        Caption(paper, "tile_fps_label", "FPS", 30);
        Origami.NumericField<float>(paper, "tile_fps", _fps, SetFps).Width(62).Show();
        if (ready) Button(paper, "tile_create_anim", Ui("创建动画砖", "Create Animated Tile"), Math.Min(165, width - 252),
            Ui("保存到 Project 并选为画笔", "Save in Project and select as brush"), CreateAnimation, true);
    }

    private void SetFps(float value) => _fps = float.IsFinite(value) ? Math.Clamp(value, .1f, 120f) : 8;

    private void DrawFrame(XEngine.Quill.Canvas canvas, Rect rect)
    {
        if (_map is not { IsDisposed: false } map || !HasSelection(map, 2) || map.GetAtlas() is not { } texture) return;
        var area = TileTools.PaletteSelection;
        int n = (int)((Time.TimeSinceStartup * _fps) % area.Count);
        canvas.SetBrushTexture(texture);
        DrawTile(canvas, map, (area.Y + n / area.Width) * map.AtlasColumns + area.X + n % area.Width,
            rect.Min.X, rect.Min.Y, rect.Size.Y, rawAtlas: true);
        canvas.ClearBrushTexture();
    }

    private void CreateAnimation()
    {
        if (_map is not { } map || !Editable(map) || !HasSelection(map, 2)) return;
        var tile = MakeAnimation(map, TileTools.PaletteSelection, _fps);
        if (tile != null) SaveBrush(map, tile, "Animated Tile", ".animatedtile");
    }

    internal static AnimatedTile? MakeAnimation(Tilemap map, TileArea area, float fps)
    {
        if (area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0 || area.Count is < 2 or > 4096 ||
            area.X + area.Width > map.AtlasColumns || area.Y + area.Height > map.AtlasRows) return null;
        // Creating assets can run before the first Scene render. Resolve the imported
        // texture directly and finish a pending upload on this explicit user action.
        var atlas = map.ActiveAtlas;
        var texture = ResolveTexture(ref atlas);
        if (!atlas.IsExplicitNull && texture == null)
        {
            TileTools.Hint = Ui("图集尚未加载", "Atlas is not ready.");
            return null;
        }
        var tile = new AnimatedTile { FramesPerSecond = fps };
        int columns = map.AtlasColumns, rows = map.TextureRows;
        // A named source texture makes the clip portable across different sheets.
        // The generated starter sheet has no asset ID, so retain its cell indices.
        bool portable = texture != null && texture.AssetID != Guid.Empty &&
            texture.Width % columns == 0 && texture.Height % rows == 0;
        if (!portable) tile.Frames = new TileBase?[area.Count];
        int w = (int)(texture?.Width ?? 0) / columns, h = (int)(texture?.Height ?? 0) / rows;
        for (int i = 0; i < area.Count; i++)
        {
            int x = area.X + i % area.Width, y = area.Y + i / area.Width;
            if (portable)
            {
                int physical = map.ResolveAtlasIndex(y * columns + x);
                if (physical < 0 || physical / columns >= rows) { tile.Dispose(); return null; }
                tile.AnimatedSprites.Add(Sprite.Create(texture!, new SpriteRect(physical % columns * w,
                    (rows - 1 - physical / columns) * h, w, h), new Float2(.5f, .5f), h));
            }
            else tile.Frames[i] = new Tile { AtlasIndex = y * columns + x };
        }
        return tile;
    }

    internal void UseProjectAsset(Tilemap map, AssetDragPayload payload)
    {
        if (!Editable(map) || payload.IsMulti || payload.AssetGuid == Guid.Empty) return;
        string name = Path.GetFileNameWithoutExtension(payload.AssetName);
        if (payload.AssetType == typeof(PrefabAsset))
            SaveBrush(map, new GameObjectTile { Prefab = new(payload.AssetGuid) }, name, ".gameobjecttile", payload.AssetGuid);
        else if (payload.AssetType == typeof(Sprite))
            SaveBrush(map, new Tile { Sprite = new(payload.AssetGuid) }, name, ".tile", payload.AssetGuid);
        else
        {
            var asset = new AssetRef<TileBase>(payload.AssetGuid);
            asset.EnsureLoaded();
            if (asset.ResWeak is { } brush) UseBrush(map, brush);
        }
    }

    private void SaveBrush(Tilemap map, TileBase tile, string name, string extension, Guid source = default)
    {
        try
        {
            if (EditorAssetBackend.Instance is not { } db) return;
            string folder = AssetCreateMenu.GetCurrentFolder();
            string prefix = string.IsNullOrEmpty(folder) ? "" : folder + "/";
            if (source != Guid.Empty && db.GetEntry(prefix + name + extension) is { } existing)
            {
                var previous = new AssetRef<TileBase>(existing.Guid);
                previous.EnsureLoaded();
                if (previous.ResWeak is GameObjectTile go && go.Prefab.AssetID == source ||
                    previous.ResWeak is Tile sprite && sprite.Sprite.AssetID == source)
                {
                    UseBrush(map, previous.ResWeak!);
                    return;
                }
            }
            string file = AssetCreateMenu.FindUniqueName(AssetCreateMenu.GetAbsoluteFolder(folder), name, extension);
            tile.Name = Path.GetFileNameWithoutExtension(file);
            db.CreateAsset(tile, prefix + file);
            var asset = new AssetRef<TileBase>(tile.AssetID);
            asset.EnsureLoaded();
            if (asset.ResWeak is not { } brush) { TileTools.Hint = Ui("创建失败，请检查 Project 目录", "Could not create the tile in Project."); return; }
            UseBrush(map, brush);
            Selection.Ping(tile.AssetID);
        }
        finally
        {
            if (tile is AnimatedTile animation)
            {
                foreach (var frame in animation.Frames) frame?.Dispose();
                foreach (var image in animation.AnimatedSprites) image.ResWeak?.Dispose();
            }
            tile.Dispose();
        }
    }

    private void UseBrush(Tilemap map, TileBase brush)
    {
        Activate(map);
        Source(true);
        TileTools.SelectAsset(brush);
        TileTools.Choose(TileMode.Freehand);
        TileTools.Hint = Ui($"已选中 {brush.Name}，可直接绘制", $"{brush.Name} is ready to paint.");
    }

    private void DrawGrid(Paper paper, Tilemap map, float width)
    {
        if (map.LayoutGrid is not { } grid)
        {
            Button(paper, "tile_add_grid", Ui("为当前层添加 Grid", "Add Grid to this layer"), 186,
                Ui("保留其他图层的坐标", "Keep other layers unchanged"), AddGrid);
            return;
        }
        Button(paper, "tile_layout", grid.Layout.ToString(), 89, Ui("网格布局", "Cell Layout"), GridLayouts);
        Caption(paper, "tile_size", Ui("格子尺寸", "Cell Size"), 72);
        Caption(paper, "tile_x", "X", 14);
        Origami.NumericField<float>(paper, "tile_width", grid.CellSize.X, GridWidth).Width(72).Show();
        Caption(paper, "tile_y", "Y", 14);
        Origami.NumericField<float>(paper, "tile_height", grid.CellSize.Y, GridHeight).Width(72).Show();
        if (width >= 500) Caption(paper, "tile_owner", grid.GameObject.Name, width - 391);
    }

    private void AddGrid()
    {
        if (_map is { } map && Editable(map) && map.LayoutGrid == null)
            GameObjectInspector.AddComponentWithUndo(map.GameObject, typeof(Grid));
    }

    private void GridLayouts()
    {
        if (_map?.LayoutGrid is not { } grid) return;
        ContextMenu.ShowAtPointer(menu =>
        {
            foreach (GridLayout layout in Enum.GetValues<GridLayout>())
                menu.Item(layout.ToString(), () => UpdateGrid(grid, grid.CellSize, layout), on: grid.Layout == layout);
        });
    }

    private void GridWidth(float x)
    {
        if (_map?.LayoutGrid is { } grid) UpdateGrid(grid, new Float3(x, grid.CellSize.Y, grid.CellSize.Z), grid.Layout);
    }

    private void GridHeight(float y)
    {
        if (_map?.LayoutGrid is { } grid) UpdateGrid(grid, new Float3(grid.CellSize.X, y, grid.CellSize.Z), grid.Layout);
    }

    internal static void UpdateGrid(Grid grid, Float3 size, GridLayout layout)
    {
        if (grid.IsDisposed || Application.IsPlaying || !float.IsFinite(size.X) || !float.IsFinite(size.Y) ||
            size.X <= 0 || size.Y <= 0 || (size == grid.CellSize && layout == grid.Layout)) return;
        Undo.Snapshot(grid);
        grid.CellSize = size;
        grid.Layout = layout;
        EditorSceneManager.MarkDirty();
    }

    private void ToggleYSort()
    {
        if (_map is not { } map || !Editable(map) || Scene.Current is not { } scene) return;
        _cameras.Clear();
        scene.CollectEnabledCameras(_cameras);
        bool individual = map.GetComponent<TilemapRenderer>()?.RenderMode == TilemapRenderer.Mode.Individual;
        if (_cameras.Count > 1 || (_cameras.Count == 1 && !IsYSorted(_cameras[0])))
        {
            string others = "";
            foreach (var other in scene.FindObjectsOfType<Tilemap>())
                if (!ReferenceEquals(other, map) && other is { IsDisposed: false })
                    others += (others.Length > 0 ? ", " : "") + other.GameObject.Name;
            ContextMenu.ShowAtPointer(menu =>
            {
                foreach (var camera in _cameras)
                {
                    string change = IsYSorted(camera) ? "" :
                        Ui($" · {camera.TransparencySort} → Y（全部透明物体）", $" · {camera.TransparencySort} → Y (all transparent objects)");
                    menu.Item("Y Sort · " + camera.GameObject.Name + change, () => SetYSort(map, camera, true),
                        on: individual && IsYSorted(camera));
                }
                if (others.Length != 0) menu.Item(Ui("场景其他层 · ", "Other layers · ") + others, static () => { }, enabled: false);
                if (!individual) menu.Item(Ui("仅切换本层为 Individual", "Individual on this layer only"), () => SetYSort(map, null, true));
                if (individual) menu.Item(Ui("仅关闭本层 Y 排序", "Use Chunk on this layer"), () => SetYSort(map, null, false));
            });
            return;
        }
        SetYSort(map, _cameras.Count == 1 ? _cameras[0] : null, !individual);
    }

    internal static bool IsYSorted(Camera camera) =>
        camera.TransparencySort == Camera.TransparencySortMode.CustomAxis && camera.TransparencySortAxis == Float3.UnitY;

    internal static void SetYSort(Tilemap map, Camera? camera, bool enabled)
    {
        if (!Editable(map) || camera is { IsDisposed: true }) return;
        var renderer = map.GetComponent<TilemapRenderer>();
        if (renderer == null && enabled)
        {
            renderer = GameObjectInspector.AddComponentWithUndo(map.GameObject, typeof(TilemapRenderer)) as TilemapRenderer;
            if (renderer == null) return;
            renderer.SortingLayer = map.SortingLayer;
            renderer.SortingOrder = map.SortingOrder;
        }
        if (renderer == null) return;
        var mode = enabled ? TilemapRenderer.Mode.Individual : TilemapRenderer.Mode.Chunk;
        if (renderer.RenderMode != mode)
        {
            Undo.Snapshot(renderer);
            renderer.RenderMode = mode;
        }
        // The camera is shared. Turning one layer off must not undo the sort axis of the other layers.
        if (enabled && camera != null && !IsYSorted(camera))
        {
            Undo.Snapshot(camera);
            camera.TransparencySort = Camera.TransparencySortMode.CustomAxis;
            camera.TransparencySortAxis = Float3.UnitY;
        }
        EditorSceneManager.MarkDirty();
        TileTools.Hint = !enabled ? Ui("当前层已切回 Chunk，相机保持不变", "Layer switched to Chunk. Camera unchanged.")
            : camera == null ? Ui("已启用 Individual，相机排序未更改", "Individual mode enabled. Camera sorting unchanged.")
            : Ui($"已启用 Y 排序 · 相机 {camera.GameObject.Name}", $"Y Sort enabled · Camera {camera.GameObject.Name}");
    }
}
