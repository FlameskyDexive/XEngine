// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Editor.Importers;

namespace XEngine.Tilemaps.Editor;

/// <summary>Scene creation and visual editing of the ordered, eight-way terrain rules.</summary>
[CustomEditor(typeof(TerrainTilemap))]
public sealed class TerrainTilemapInspector : CustomEditor
{
    [MenuItem("GameObject/2D/Terrain Tilemap", priority: 42)]
    private static void Create()
    {
        GameObject go = HierarchyPanel.CreateGameObject("Terrain Tilemap", MenuContext.ActiveGameObject, registerUndo: false);
        Undo.RegisterCreatedObject(go, TerrainPainter.Ui("新建地形图层", "Create terrain layer"));
        go.AddComponent<TerrainTilemap>();
        Selection.Select(go);
        TerrainPainter.Open();
    }

    /// <inheritdoc/>
    public override void OnGUI(Paper paper, string id, object target)
    {
        var map = (TerrainTilemap)target;
        Origami.Button(paper, id + "_paint", "Open Tile Painter", TerrainPainter.Open).Show();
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
        var previous = map.Atlas.AssetID;
        PropertyGridUtils.Draw(paper, id + "_settings", target, _ =>
        {
            if (map.Atlas.AssetID != previous && map.CellCount == 0 && !map.Atlas.IsExplicitNull)
                (map.Columns, map.Rows) = MatchGrid(map.Atlas);
            Changed(map);
        });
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
                        string text = bit == 0 ? "◆" : required ? "+" : forbidden ? "−" : "·";
                        var box = paper.Box(rid + "_c" + row + col).Size(27, 26).Rounded(4)
                            .BackgroundColor(required ? EditorTheme.Selected : EditorTheme.Hover)
                            .Text(text, EditorTheme.DefaultFont!).TextColor(EditorTheme.Ink500)
                            .Alignment(TextAlignment.MiddleCenter);
                        if (bit == 0) continue;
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

    private static (int cols, int rows) MatchGrid(AssetRef<Texture2D> atlas)
    {
        atlas.EnsureLoaded();
        return atlas.Res is { IsDisposed: false } texture
            ? TerrainPainter.Slice((int)texture.Width, (int)texture.Height, TextureSpriteMeta.Load(atlas.AssetID))
            : (1, 1);
    }

    private static void Changed(TerrainTilemap map)
    {
        map.Refresh();
        EditorSceneManager.MarkDirty();
    }
}
