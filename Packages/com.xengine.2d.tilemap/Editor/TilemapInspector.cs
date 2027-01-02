// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using System.IO;

using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Importers;
using XEngine.Editor.Inspector;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

/// <summary>Scene creation and visual editing of the ordered, eight-way terrain rules.</summary>
[CustomEditor(typeof(Tilemap))]
public sealed class TilemapInspector : CustomEditor
{
    [MenuItem("GameObject/2D/Tilemap", priority: 42)]
    private static void Create()
    {
        if (Scene.Current == null || Application.IsPlaying) return;
        var map = CreateLayer(MenuContext.ActiveGameObject, "Tilemap", createGrid: true);
        Selection.Select(map.GameObject);
        TerrainPainter.Open();
    }

    internal static Tilemap CreateLayer(GameObject? parent, string name, bool createGrid)
    {
        GameObject? root = null;
        var grid = parent?.GetComponentInParent<Grid>();
        if (createGrid && grid is null)
        {
            root = HierarchyPanel.CreateGameObject("Grid", parent, select: false, beginRename: false, registerUndo: false);
            root.Transform.LocalPosition = Float3.Zero;
            root.AddComponent<Grid>();
            parent = root;
        }
        else if (createGrid && grid != null) parent = grid.GameObject;
        var go = HierarchyPanel.CreateGameObject(name, parent, select: false, beginRename: false, registerUndo: false);
        go.Transform.LocalPosition = Float3.Zero;
        var map = go.AddComponent<Tilemap>();
        go.AddComponent<TilemapRenderer>();
        Undo.RegisterCreatedObject(root ?? go, TerrainPainter.Ui("新建 Tilemap", "Create Tilemap"));
        return map;
    }

    private static readonly HashSet<string> SharedFields = [nameof(Tilemap.TileSet), nameof(Tilemap.ObstacleTilemap), nameof(Tilemap.Atlas), nameof(Tilemap.Columns), nameof(Tilemap.Rows)];

    internal static void SelectTileSet(TileSet set)
    {
        if (EditorAssetBackend.Instance?.GetEntry(set.AssetID) is not { } entry) return;
        Selection.Select(new ContentItem
        {
            Guid = entry.Guid, RelativePath = entry.Path, Name = Path.GetFileName(entry.Path), TypeLabel = "TileSet"
        });
        Selection.Ping(entry.Guid);
    }

    // Import the serialized copy before attaching it. The embedded palette must
    // stay independent so removing the reference or undoing restores it exactly.
    internal static void SaveTileSet(Tilemap map)
    {
        if (map.IsDisposed || Application.IsPlaying || !map.TileSet.IsExplicitNull ||
            EditorAssetBackend.Instance is not { } db) return;
        string folder = AssetCreateMenu.GetCurrentFolder();
        string name = AssetCreateMenu.FindUniqueName(AssetCreateMenu.GetAbsoluteFolder(folder), "TileSet", ".asset");
        var copy = new TileSet { Atlas = map.Atlas, Columns = map.Columns, Rows = map.Rows, AtlasLayout = map.AtlasLayout, Brushes = map.Brushes };
        try
        {
            db.CreateAsset(copy, string.IsNullOrEmpty(folder) ? name : folder + "/" + name);
            var asset = new AssetRef<TileSet>(copy.AssetID);
            asset.EnsureLoaded();
            if (asset.Res is not { } set) return;
            Undo.Snapshot(map);
            map.TileSet = asset;
            Changed(map);
            Selection.Ping(set.AssetID);
        }
        finally { copy.Dispose(); }
    }

    private readonly List<Camera> _cameras = [];

    private void Sorting(Paper paper, string id, Tilemap map)
    {
        if (map.GetComponent<TilemapRenderer>() is not { } renderer)
        {
            Origami.Button(paper, id + "_renderer", "Add Tilemap Renderer", () =>
            {
                if (map.IsDisposed || Application.IsPlaying || map.GetComponent<TilemapRenderer>() != null) return;
                if (GameObjectInspector.AddComponentWithUndo(map.GameObject, typeof(TilemapRenderer)) is TilemapRenderer added)
                {
                    added.SortingLayer = map.SortingLayer;
                    added.SortingOrder = map.SortingOrder;
                    EditorSceneManager.MarkDirty();
                }
            }).Disabled(Application.IsPlaying).Show();
            return;
        }
        bool individual = renderer.RenderMode == TilemapRenderer.Mode.Individual;
        Origami.Button(paper, id + "_sort", individual
            ? TerrainPainter.Ui("切换到分块渲染 · Chunk", "Use Chunk mode")
            : TerrainPainter.Ui("启用 Y 排序 · Individual", "Enable Y Sort · Individual"),
            () =>
            {
                if (renderer.IsDisposed || Application.IsPlaying) return;
                Undo.Snapshot(renderer);
                renderer.RenderMode = individual ? TilemapRenderer.Mode.Chunk : TilemapRenderer.Mode.Individual;
                EditorSceneManager.MarkDirty();
            }).Disabled(Application.IsPlaying).Show();
        if (!individual || Scene.Current is not { } scene) return;
        _cameras.Clear();
        scene.CollectEnabledCameras(_cameras);
        if (_cameras.Count == 1 && _cameras[0] is { } camera)
        {
            if (TerrainPainter.IsYSorted(camera)) return;
            Origami.Button(paper, id + "_axis", TerrainPainter.Ui("将相机透明排序轴设为 Y", "Set camera transparency sort axis to Y"),
                () => TerrainPainter.SetYSort(map, camera, true)).Disabled(Application.IsPlaying).Show();
        }
        else Origami.Label(paper, id + "_axis", "Camera · Transparency Sort → Custom Axis (0, 1, 0)").Show();
    }

    /// <inheritdoc/>
    public override void OnGUI(Paper paper, string id, object target)
    {
        var map = (Tilemap)target;
        Origami.Button(paper, id + "_paint", "Open Tile Palette", TerrainPainter.Open).Show();
        Sorting(paper, id, map);
        PropertyGridUtils.DrawField(paper, id + "_set", "TileSet", typeof(AssetRef<TileSet>), map.TileSet, value =>
        {
            if (map.IsDisposed || Application.IsPlaying || value is not AssetRef<TileSet> set || map.TileSet == set) return;
            Undo.Snapshot(map);
            map.TileSet = set;
            Changed(map);
        });
        PropertyGridUtils.DrawField(paper, id + "_walls", TerrainPainter.Ui("寻路障碍层", "Obstacle Tilemap"),
            typeof(Tilemap), map.ObstacleTilemap, value =>
            {
                if (Application.IsPlaying || map.IsDisposed || ReferenceEquals(value, map) ||
                    ReferenceEquals(value, map.ObstacleTilemap)) return;
                Undo.Snapshot(map);
                map.ObstacleTilemap = value as Tilemap;
                EditorSceneManager.MarkDirty();
            });
        if (map.GetComponent<TilemapCollider2D>() is not { } collider)
        {
            Origami.Button(paper, id + "_collision", TerrainPainter.Ui("添加 Tilemap 碰撞体 2D", "Add Tilemap Collider 2D"), () =>
            {
                if (map.IsDisposed || Application.IsPlaying || map.GetComponent<TilemapCollider2D>() is not null) return;
                GameObjectInspector.AddComponentWithUndo(map.GameObject, typeof(TilemapCollider2D));
                EditorSceneManager.MarkDirty();
            }).Disabled(Application.IsPlaying).Show();
        }
        else if (Application.IsPlaying)
            Origami.Label(paper, id + "_shapes", TerrainPainter.Ui(
                $"碰撞区块 {collider.ChunkCount}   形状 {collider.ShapeCount}",
                $"Collision chunks {collider.ChunkCount}   Shapes {collider.ShapeCount}")).Show();
        if (!map.TileSet.IsExplicitNull)
        {
            PropertyGridUtils.DrawField(paper, id + "_animation", "Animation Frame Rate", typeof(float), map.AnimationFrameRate, value =>
            {
                if (map.IsDisposed || value is not float rate || map.AnimationFrameRate == rate) return;
                Undo.Snapshot(map);
                map.AnimationFrameRate = rate;
                EditorSceneManager.MarkDirty();
            });
            if (map.TileSet.Res is { } set)
            {
                Origami.Label(paper, id + "_cells", $"{map.CellCount} cells   ·   {map.AtlasColumns} × {map.AtlasRows}   ·   {set.Tiles.Count} tiles").Show();
                TerrainPainter.DrawSheet(paper, id, set);
                Origami.Button(paper, id + "_editset", TerrainPainter.Ui("编辑共享 TileSet", "Edit shared TileSet"),
                    () => SelectTileSet(set)).Show();
            }
            else Origami.Label(paper, id + "_missing", TerrainPainter.Ui("TileSet 暂不可用", "TileSet unavailable")).Show();
            return;
        }
        Origami.Button(paper, id + "_saveSet", TerrainPainter.Ui("另存为 TileSet", "Save as TileSet"),
            () => SaveTileSet(map)).Disabled(Application.IsPlaying).Show();
        if (TileTools.NeedsAtlas(map))
        {
            Origami.Label(paper, id + "_help", TerrainPainter.Ui("把 Project 里的 PNG 拖到下方图集框", "Drop a texture from Project in the Atlas field")).Show();
            PropertyGridUtils.DrawField(paper, id + "_atlas", TerrainPainter.Ui("图集", "Atlas"),
                typeof(AssetRef<Texture2D>), map.Atlas, value =>
                {
                    if (map.IsDisposed || Application.IsPlaying || value is not AssetRef<Texture2D> atlas || atlas.IsExplicitNull) return;
                    var (cols, rows) = MatchGrid(atlas);
                    TerrainPainter.ChangeSheet(map, atlas, cols, rows);
                });
            return;
        }
        Origami.Label(paper, id + "_cells", $"{map.CellCount} cells    {map.AtlasColumns} × {map.AtlasRows} atlas").Show();
        if (paper.IsParentHovered || paper.WantsCaptureKeyboard) Undo.SnapshotIfInteracting(map, paper);
        TerrainPainter.DrawSheet(paper, id, map);
        Origami.PropertyGrid(paper, id + "_settings", target, EditorApplication.PropertyGridConfig)
            .ExcludeFields(SharedFields).Overrides(PropertyGridUtils.OverriddenFields)
            .OnChanged(_ => Changed(map)).Show();
        Origami.Label(paper, id + "_rules", "Overrides   ·   + Match    − Exclude    · Any").Show();
        for (int i = 0; i < map.Brushes.Count; i++)
        {
            TerrainBrush brush = map.Brushes[i];
            if (brush == null) continue;
            string key = id + "_brush" + i;
            Origami.Button(paper, key + "_new", "+ Rule  /  " + brush.Name, () =>
            {
                Undo.Snapshot(map);
                brush.Rules.Add(new TerrainRule { Tile = brush.FirstTile });
                Changed(map);
            }).Show();
            for (int j = 0; j < brush.Rules.Count; j++)
            {
                TerrainRule rule = brush.Rules[j];
                if (rule == null) continue;
                string rid = key + "_rule" + j;
                Origami.Label(paper, rid + "_label", $"Rule {j + 1}    →    Tile {rule.Tile}").Show();
                for (int row = 0; row < 3; row++)
                {
                    using var scope = paper.Row(rid + "_r" + row).Height(28).RowBetween(3).Enter();
                    for (int col = 0; col < 3; col++)
                    {
                        Neighbours bit = Directions[row * 3 + col];
                        bool required = (rule.Required & bit) != 0;
                        bool forbidden = (rule.Forbidden & bit) != 0;
                        int terrainId = bit == 0 ? 0 : rule.Terrains[bit];
                        string text = bit == 0 ? "◆" : terrainId > 0 ? terrainId.ToString()
                            : terrainId == TerrainNeighbours.Empty ? "0" : required ? "+" : forbidden ? "−" : "·";
                        var box = paper.Box(rid + "_c" + row + col).Size(27, 26).Rounded(4)
                            .BackgroundColor(required || terrainId > 0 ? EditorTheme.Selected : EditorTheme.Hover)
                            .Text(text, EditorTheme.DefaultFont!).TextColor(EditorTheme.Ink500)
                            .Alignment(TextAlignment.MiddleCenter);
                        if (bit == 0) continue;
                        if (rule.Terrains != default)
                        {
                            box.Tooltip(TerrainPainter.Ui("在 Tile Palette → 画接边 中编辑过渡", "Edit transitions in Tile Palette → Paint Rules"));
                            continue;
                        }
                        box.OnClick(_ =>
                        {
                            Undo.Snapshot(map);
                            rule.Required &= ~bit;
                            rule.Forbidden &= ~bit;
                            if (required) rule.Forbidden |= bit;
                            else if (!forbidden) rule.Required |= bit;
                            Changed(map);
                        });
                    }
                }
            }
        }
    }

    private static readonly Neighbours[] Directions =
    [
        Neighbours.NorthWest, Neighbours.North, Neighbours.NorthEast,
        Neighbours.West, Neighbours.None, Neighbours.East,
        Neighbours.SouthWest, Neighbours.South, Neighbours.SouthEast
    ];

    internal static (int cols, int rows) MatchGrid(AssetRef<Texture2D> atlas)
    {
        atlas.EnsureLoaded();
        return atlas.Res is { IsDisposed: false } texture
            ? TerrainPainter.Slice((int)texture.Width, (int)texture.Height, TextureSpriteMeta.Load(atlas.AssetID))
            : (1, 1);
    }

    private static void Changed(Tilemap map)
    {
        map.Refresh();
        EditorSceneManager.MarkDirty();
    }
}

/// <summary>Choose collision by terrain name without tying rules to resolved edge sprites.</summary>
[CustomEditor(typeof(TilemapCollider2D))]
public sealed partial class TilemapColliderInspector : CustomEditor
{
    private static readonly HashSet<string> ExcludedFields = ["usedByComposite"];

    /// <inheritdoc/>
    public override void OnGUI(Paper paper, string id, object target)
    {
        var collider = (TilemapCollider2D)target;
        Undo.SnapshotIfInteracting(collider, paper);
        if (collider.UsedByComposite)
            Origami.Label(paper, id + "_composite", TerrainPainter.Ui(
                "地形已自动合并，请关闭 Used By Composite 以启用碰撞。",
                "Disable Used By Composite to enable the built-in terrain collision.")).Show();
        if (collider.GetComponent<Tilemap>() is { } map)
        {
            DrawSelectedRule(paper, id + "_current", map, collider);
            Origami.Label(paper, id + "_solid", TerrainPainter.Ui("参与碰撞的地形", "Solid terrains")).Show();
            for (int i = 0; i < map.ActiveBrushes.Count; i++)
            {
                TerrainBrush brush = map.ActiveBrushes[i];
                if (brush == null || brush.Id <= 0) continue;
                int terrain = brush.Id;
                PropertyGridUtils.DrawField(paper, id + "_terrain_" + i, brush.Name, typeof(bool),
                    !collider.PassableTerrainIds.Contains(terrain), value =>
                    {
                        if (collider.IsDisposed || value is not bool solid) return;
                        Undo.Snapshot(collider);
                        if (solid) collider.PassableTerrainIds.Remove(terrain);
                        else if (!collider.PassableTerrainIds.Contains(terrain)) collider.PassableTerrainIds.Add(terrain);
                        collider.Refresh();
                        EditorSceneManager.MarkDirty();
                    });
            }
        }
        Origami.Label(paper, id + "_fixed", TerrainPainter.Ui("可穿过的固定砖填入 Passable Tiles（从 0 开始）",
            "Passable Tiles uses zero-based fixed tile indices.")).Show();
        Origami.PropertyGrid(paper, id + "_settings", target, EditorApplication.PropertyGridConfig)
            .ExcludeFields(collider.UsedByComposite ? null : ExcludedFields)
            .OnChanged(_ => { collider.Refresh(); EditorSceneManager.MarkDirty(); })
            .Overrides(PropertyGridUtils.OverriddenFields).Show();
    }
}
