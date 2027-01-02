// validate.py copies this into Editor only in its disposable project.
using XEngine.Editor.Core;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

/// <summary>Two stacked tiles. Tile zero has red above green, tile one is blue.</summary>
[ExecuteAlways]
public sealed class AtlasProbe : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (GetComponent<Tilemap>() is not { IsDisposed: false } map) return;
        var texture = Texture2D.FromRgbaPixels(
            [0,0,255,255, 0,0,255,255, 255,0,0,255, 0,255,0,255], 1, 4, flipY: true);
        texture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        map.Atlas = texture;
        map.Columns = 1;
        map.Rows = 2;
        map.AtlasLayout = new TileAtlasLayout { Slots = [1, 0] };
        map.GetComponent<TilemapRenderer>()!.SortingOrder = 5;
        map.SetTile(0, 0, 0);
        map.SetTile(0, -1, 1);
    }
}

/// <summary>Seed a non-default palette and manual cell, then remove this component before saving.</summary>
[ExecuteAlways]
public sealed class PaletteProbe : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (GetComponent<Tilemap>() is not { IsDisposed: false } map) return;
        map.Brushes.Add(new TerrainBrush
        {
            Id = 27, Name = "Shore", Mode = TerrainMode.Single, FirstTile = 4,
            Rules = [new TerrainRule { CompareTo = 3, Required = Neighbours.East,
                Forbidden = Neighbours.South | Neighbours.West, Tile = 103 }]
        });
        map.SetCell(127, 10, 27);
        map.SetCell(128, 10, 3);
        map.SetTile(125, 10, 0);
        var collider = GetComponent<TilemapCollider2D>()!;
        collider.PassableTerrainIds.Add(3);
        collider.PassableTiles.Add(9);
        var material = ScriptableObject.CreateInstance<PhysicsMaterial2D>();
        material.Friction = 0.83f;
        material.Restitution = 0.25f;
        var rubber = ScriptableObject.CreateInstance<PhysicsMaterial2D>();
        rubber.Friction = .17f;
        rubber.Restitution = .91f;
        collider.Rules.Add(new TileCollisionRule
        {
            Source = TileCollisionSource.AtlasTile, Id = 103, Shape = TileCollisionShape.Polygon, OneWay = true,
            Material = material, Points = [new(0, 0), new(1, 0), new(1, 0.75f), new(0, 0.75f)],
            PrimaryPhysics = new() { Platform = TilePlatformMode.TwoWay },
            AdditionalContours = [
                new() { Physics = new() { Platform = TilePlatformMode.OneWay, Material = rubber },
                    Points = [new(.05f, .8f), new(.25f, .8f), new(.25f, .95f), new(.05f, .95f)] },
                new() { IsHole = true, Physics = new() { Platform = TilePlatformMode.TwoWay },
                    Points = [new(.1f, .1f), new(.3f, .1f), new(.3f, .35f), new(.1f, .35f)] }
            ]
        });
        collider.OnValidate();
    }
}

/// <summary>Observe the existing collider after each separate CLI undo or redo transaction.</summary>
[ExecuteAlways]
public sealed class PreviewProbe : MonoBehaviour
{
    /// <summary>Read by the CLI after replay.</summary>
    public int Chunks;
    /// <summary>Count the saved boundaries separately from the painted cells.</summary>
    public int Contours;
    /// <summary>Restored contour overrides from the inspector snapshot.</summary>
    public bool HasWallOverride;
    /// <summary>Both direct Tile references must survive stroke replay.</summary>
    public int AssetTiles;
    /// <summary>Observe the other layer's asset across undo, redo and re-import.</summary>
    public float SavedCost;
    /// <summary>Resolved tile on the shared layer after a rule edit.</summary>
    public int EdgeTile;
    /// <summary>Resolved transition from multiple named edges and a corner.</summary>
    public int TransitionTile;
    public int PhysicalSlot;

    /// <inheritdoc/>
    public override void OnEnable()
    {
        Sample();
        Undo.OnUndoRedo += Sample;
    }

    /// <inheritdoc/>
    public override void OnDisable() => Undo.OnUndoRedo -= Sample;

    internal void Sample()
    {
        var collider = GetComponent<TilemapCollider2D>()!;
        collider.ProcessTilemapChanges();
        var map = GetComponent<Tilemap>()!;
        AssetTiles = (map.GetAnimationFrameCount(81, 80) == 2 ? 1 : 0) +
            (map.GetTile(82, 80) is GameObjectTile && map.GetInstantiatedObject(82, 80) == null ? 1 : 0);
        foreach (var layer in Scene.Current!.FindObjectsOfType<Tilemap>())
            if (layer?.GameObject.Name == "Legacy")
            {
                PhysicalSlot = layer.ResolveAtlasIndex(142);
                SavedCost = layer.TileSet.Res?.GetTileData(9)?.MoveCost ?? -1;
                EdgeTile = layer.GetTileIndex(-33, -32);
                TransitionTile = layer.GetTileIndex(-25, -28);
            }
        Chunks = collider.ChunkCount;
        Contours = collider.Rules.Count == 0 ? 0 : collider.Rules[0].ContourCount;
        HasWallOverride = Contours == 2 && collider.Rules[0].GetContourPhysics(1).Platform == TilePlatformMode.OneWay;
    }
}

/// <summary>Exercise the real editor brush inside a CLI undo transaction.</summary>
[ExecuteAlways]
public sealed class StrokeProbe : MonoBehaviour
{
    /// <summary>Read by the CLI after the component is added.</summary>
    public string Result = "not run";

    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (Result == "PASS") return;
        if (GetComponent<Tilemap>() is not { IsDisposed: false } map) return;
        var ray = new Ray(new Float3(-0.25f, -1.5f, -4f), new Float3(0, 0, 1));
        if (!TerrainScenePainter.TryCell(map, ray, out int x, out int y) || x != -1 || y != -2)
        {
            Result = "Ray picked the wrong cell";
            return;
        }
        // The sample uses the procedural atlas, so its rendered grid stays 8 × 18.
        // Include an explicit slice edit to check both settings and cells on replay.
        TerrainPainter.ChangeSheet(map, map.Atlas, 4, 9);
        var stroke = new TerrainPainter.Stroke(map);
        map.PaintLine(-2, 2, 2, 2, 2);
        map.SetCell(0, 2, 3);
        map.SetCell(80, 80, 1); // One new chunk outside the camera.
        map.SetTile(81, 80, new AnimatedTile { Frames = [new Tile { AtlasIndex = 0 }, new Tile { AtlasIndex = 1 }] });
        map.SetTile(82, 80, new GameObjectTile());
        stroke.Commit(map);
        // Explicit paint actions suppress simultaneous inspector snapshots. Simulate the
        // separate contour gesture in its own group inside the CLI's single transaction.
        Undo.IncrementGroup();
        var collider = GetComponent<TilemapCollider2D>()!;
        Undo.Snapshot(collider);
        collider.Rules.Add(new TileCollisionRule
        {
            Id = 3, Shape = TileCollisionShape.Polygon,
            AdditionalContours = [new() { IsHole = true, Physics = new() { Platform = TilePlatformMode.OneWay },
                Points = [new(.2f, .2f), new(.8f, .2f), new(.5f, .8f)] }]
        });
        collider.Refresh();
        Undo.IncrementGroup();
        foreach (var layer in Scene.Current!.FindObjectsOfType<Tilemap>())
            if (layer?.GameObject.Name == "Legacy")
            {
                var remap = new TileAtlasRemap(144, null, [], 144, []);
                for (int i = 0; i < 144; i++) remap.Targets[i] = i;
                TerrainPainter.ApplyMapping(layer.TileSet.Res!, default, 8, 18, remap);
                TerrainPainter.PaintCosts(layer.TileSet.Res!, [9, 10], 2);
                TerrainPainter.PaintRules(layer, 1, new()
                {
                    [61] = new(Neighbours.North, (Neighbours)15),
                    [58] = new(0, (Neighbours)255, new TerrainNeighbours { East = 3, North = 2, NorthEast = 2, West = TerrainNeighbours.Empty })
                });
            }
        Undo.IncrementGroup();
        GetComponent<PreviewProbe>()!.Sample();
        Result = "PASS";
    }
}

/// <summary>Exercise the editor's conversion to a Project asset and legacy scene loading.</summary>
[ExecuteAlways]
public sealed class SharedSetProbe : MonoBehaviour
{
    /// <summary>Read by validate.py after reopening the scene.</summary>
    public string Result = "not run";

    /// <inheritdoc/>
    public override void OnEnable()
    {
        var map = GetComponent<Tilemap>()!;
        if (map.TileSet.IsExplicitNull)
        {
            var db = XEngine.Editor.EditorAssetBackend.Instance!;
            var tile = new Tile { AtlasIndex = 11 };
            db.CreateAsset(tile, "Shared.tile");
            if (tile.AssetID == System.Guid.Empty) throw new System.InvalidOperationException("Tile asset missing");
            map.SetTile(-30, -32, tile);
            var water = new AnimatedTile { Frames = [new Tile { AtlasIndex = 2 }, new Tile { AtlasIndex = 3 }] };
            db.CreateAsset(water, "Water.animatedtile");
            map.Atlas = new AssetRef<Texture2D>(db.PathToGuid("Frames.png"));
            map.Columns = map.Rows = 4;
            var hashes = TileAtlasRemap.Read(map.Atlas, 4, 4);
            if (hashes.Length != 16 * 16) throw new System.InvalidOperationException("texture cache fingerprints unavailable");
            map.AtlasLayout = new TileAtlasLayout { Fingerprints = (byte[])hashes.Clone() };
            if (TerrainPainter.CheckReimport(map)) throw new System.InvalidOperationException("unchanged source prompted");
            map.AtlasLayout = new TileAtlasLayout { Fingerprints = (byte[])hashes.Clone() };
            map.AtlasLayout.Fingerprints[0] ^= 1;
            if (!TerrainPainter.CheckReimport(map) || TerrainPainter.CheckReimport(map))
                throw new System.InvalidOperationException("reimport should prompt only once");
            map.AtlasLayout = null;
            var clip = TerrainPainter.MakeAnimation(map, new TileArea(1, 1, 2, 2), 12) ??
                throw new System.InvalidOperationException($"Frames texture {map.Atlas.AssetID}, ready={map.Atlas.Res != null}, kind={db.GetEntry("Frames.png")?.MainAssetType}, hint={TileTools.Hint}");
            db.CreateAsset(clip, "Frames.animatedtile");
            map.Atlas = default;
            map.Columns = 8;
            map.Rows = 18;
            map.SetTile(-27, -32, clip);
            var template = new GameObject("Saved chest");
            template.AddComponent<Grid>();
            db.CreateAsset(template, "Chest.prefab");
            var panel = new TerrainPainter();
            var payload = new XEngine.Editor.GUI.AssetDragPayload(template.AssetID, "Chest.prefab", typeof(PrefabAsset));
            panel.UseProjectAsset(map, payload);
            var chest = TileTools.Asset as GameObjectTile;
            panel.UseProjectAsset(map, payload);
            if (chest == null || chest.Prefab.AssetID != template.AssetID || chest.AssetID == System.Guid.Empty ||
                TileTools.Asset?.AssetID != chest.AssetID || db.GetEntry("Chest.gameobjecttile")?.Guid != chest.AssetID)
                throw new System.InvalidOperationException("Prefab drop failed to create or reuse GameObject Tile");
            TileTools.Terrain(1);
            template.Dispose();
            map.SetTile(-29, -32, water);
            map.SetTile(-28, -32, chest);
            Scene.Current!.FindObjectsOfType<Camera>()[0]!.GameObject.AddComponent<NavMeshAgent2D>().Tilemap = map;
            map.Brushes[0].Name = "Shared meadow";
            int[] slots = new int[144];
            for (int i = 0; i < slots.Length; i++) slots[i] = i;
            (slots[142], slots[143]) = (143, 142);
            map.AtlasLayout = new TileAtlasLayout { Slots = slots, Fingerprints = hashes };
            TilemapInspector.SaveTileSet(map);
            TerrainPainter.PaintCosts(map.TileSet.Res!, [9, 11], 3.5f);
            TerrainPainter.PaintCosts(map.TileSet.Res!, [11], 0);
            map.Brushes[0].Name = "Embedded meadow";
            TerrainPainter.PaintRules(map, 1, new()
            {
                [61] = new(Neighbours.None, (Neighbours)15),
                [58] = new(0, (Neighbours)255, new TerrainNeighbours { East = 3, North = 2, NorthEast = 3, West = TerrainNeighbours.Empty })
            });
            map.SetCell(-25, -28, 1);
            map.SetCell(-25, -27, 2);
            map.SetCell(-24, -28, 3);
            map.SetCell(-24, -27, 3);
            map.SetCell(-33, -32, 1);
            map.SetTile(-31, -32, new Tile { AtlasIndex = 9 });
            Result = "created";
            return;
        }
        if (map.ResolveAtlasIndex(142) != 143 || map.TileSet.Res?.AtlasLayout?.Fingerprints.Length != 256)
        { Result = "lost saved atlas mapping"; return; }
        if (map.TileSet.Res?.GetTileData(9)?.MoveCost != 3.5f || map.TileSet.Res.GetTileData(11)?.MoveCost != 0)
        { Result = "lost painted TileSet costs"; return; }
        if (map.GetTile(-27, -32) is not AnimatedTile { FrameCount: 4, FramesPerSecond: 12 } savedClip ||
            savedClip.AnimatedSprites.Count != 4 || savedClip.AnimatedSprites[0].Res?.Rect is not { X: 2, Y: 4 } ||
            savedClip.AnimatedSprites[3].Res?.Rect is not { X: 4, Y: 2 } ||
            savedClip.AnimatedSprites[3].Res?.Texture.AssetID != XEngine.Editor.EditorAssetBackend.Instance!.PathToGuid("Frames.png"))
        { Result = "lost frame UVs or texture reference"; return; }
        if (map.GetTileIndex(-33, -32) != 61) { Result = "lost painted terrain rule"; return; }
        if (map.GetTileIndex(-25, -28) != 58 ||
            map.GetTileIndex(-25, -28, new System.Collections.Generic.Dictionary<(int, int), int> { [(-24, -27)] = 2 }) != 61)
        { Result = "lost multi-terrain corner or preview"; return; }
        var instance = map.GetInstantiatedObject(-28, -32);
        if (Scene.Current!.FindObjectsOfType<Camera>()[0]!.GetComponent<NavMeshAgent2D>()?.Tilemap != map) { Result = "lost agent reference"; return; }
        if (map.GetAnimationFrameCount(-29, -32) != 2 || map.GetTile(-28, -32) is not GameObjectTile)
        { Result = "lost animated or object tile"; return; }
        if (Application.IsPlaying ? instance?.GetComponent<Grid>() == null || map.GameObject.ChildCount != 1
            : instance != null || map.GameObject.ChildCount != 0)
        { Result = $"unexpected prefab instances {map.GameObject.ChildCount}"; return; }
        Result = map.TileSet.Res != null && map.TileSet.AssetID != System.Guid.Empty &&
            map.ActiveBrushes[0].Name == "Shared meadow" && map.Brushes[0].Name == "Embedded meadow" &&
            map.GetCell(-33, -32) == 1 && map.GetTile(-31, -32) is Tile { AtlasIndex: 9 } &&
            map.GetTile(-30, -32) is Tile { AtlasIndex: 11 } saved && saved.AssetID != System.Guid.Empty &&
            map.ChunkCount == 2 ? "PASS" :
            $"set={map.TileSet.AssetID}, shared={map.ActiveBrushes[0].Name}, local={map.Brushes[0].Name}, " +
            $"terrain={map.GetCell(-33, -32)}, inline={map.GetTileIndex(-31, -32)}, asset={map.GetTileIndex(-30, -32)}, " +
            $"tile={map.GetTile(-30, -32)?.AssetID}, chunks={map.ChunkCount}";
    }
}

/// <summary>A red tile overlaps a blue sprite on the same layer and order.</summary>
[ExecuteAlways]
public sealed class YSortProbe : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        var camera = Scene.Current!.FindObjectsOfType<Camera>()[0]!;
        camera.TransparencySort = Camera.TransparencySortMode.CustomAxis;
        camera.TransparencySortAxis = Float3.UnitY;
        var renderer = GetComponent<TilemapRenderer>()!;
        renderer.RenderMode = TilemapRenderer.Mode.Individual;
        renderer.SortingOrder = 20;
        renderer.YSortOrigin = -.5f;
        var map = GetComponent<Tilemap>()!;
        var sheet = Texture2D.FromRgbaPixels([255,0,0,255, 0,255,0,255], 2, 1);
        sheet.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        var red = Sprite.Create(sheet, new SpriteRect(0, 0, 1, 1), Float2.Zero, 1);
        var green = Sprite.Create(sheet, new SpriteRect(1, 0, 1, 1), Float2.Zero, 1);
        map.SetTile(0, 0, new AnimatedTile { AnimatedSprites = [red, green], PauseAnimation = true });
        var actor = GetComponent<SpriteRenderer>()!;
        actor.SortingOrder = 20;
        var blue = Texture2D.FromRgbaPixels([0,0,255,255], 1, 1);
        actor.Sprite = Sprite.Create(blue, new SpriteRect(0, 0, 1, 1), Float2.Zero, 1);
    }
}

/// <summary>Change only the sampled frame between two screenshots.</summary>
[ExecuteAlways]
public sealed class NextFrameProbe : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable() => GetComponent<Tilemap>()!.GetTile<AnimatedTile>(0, 0)!.StartFrame = 1;
}
