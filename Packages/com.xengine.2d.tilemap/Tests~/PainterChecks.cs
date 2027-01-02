// Compiled only by validate.py in its temporary editor assembly.
using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.GUI;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;
using PolygonTool = XEngine.Tilemaps.Editor.TilemapColliderInspector.PolygonTool;

namespace XEngine.Tilemaps.Editor;

/// <summary>Drive the actual scene tool with a keyboard and pointer handler in a headless editor.</summary>
[ExecuteAlways]
public sealed class PainterChecks : MonoBehaviour
{
    /// <summary>Read by the CLI.</summary>
    public string Result = "not run";

    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (Result != "not run") return;
        var input = new BrushInput();
        Input.PushHandler(input);
        try { Run(GetComponent<Tilemap>()!, input); Result = "PASS"; }
        catch (Exception error) { Result = error.ToString(); }
        finally { Input.PopHandler(); }
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Run(Tilemap map, BrushInput input)
    {
        var scene = map.GameObject.Scene!;
        static byte[] Pixels(params byte[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++) { bytes[i * 4] = values[i]; bytes[i * 4 + 3] = 255; }
            return TileAtlasRemap.Fingerprint(bytes, 2, 2, 2, 2);
        }
        var original = Pixels(3, 4, 1, 2);
        var moved = Pixels(1, 3, 2, 4);
        var reorder = new TileAtlasRemap(4, null, original, 4, moved);
        var layout = reorder.Finish();
        Expect(layout.Slots.AsSpan().SequenceEqual([2, 0, 3, 1]), "top-left fingerprint matching");
        var repeat = new TileAtlasRemap(4, layout, moved, 4, original).Finish();
        Expect(repeat.Slots.Length == 0 && repeat.Resolve(3) == 3, "second import stable IDs");
        var ambiguous = new TileAtlasRemap(4, null, original, 4, Pixels(1, 1, 2, 4));
        Expect(ambiguous.Missing == 0 && ambiguous.Targets[2] == -1, "ambiguous and removed tiles require review");
        ambiguous.Targets[0] = 2;
        ambiguous.Targets[2] = -2;
        Expect(ambiguous.Finish().Slots.AsSpan().SequenceEqual([2, 0, -1, 1, 3]), "manual fix preserves unused new art");
        var camera = scene.FindObjectsOfType<Camera>()[0]!;
        var editor = XEngine.Editor.EditorRegistries.FindSceneViewEditor(map.GameObject) as TerrainScenePainter
            ?? throw new InvalidOperationException("Scene brush is not registered");
        editor.OnActivate(map.GameObject);
        TileTools.Terrain(1);
        TileTools.Enabled = false;
        var viewport = new Rect(0, 0, 800, 600);
        bool Frame(int x, int y, KeyCode? key = null, bool hold = false, bool hover = true)
        {
            input.Key = key;
            input.Down = hold && !input.Held;
            input.Up = !hold && input.Held;
            input.Held = hold;
            Ray ray = new(new Float3(x + .5f, y + .5f, -4), new Float3(0, 0, 1));
            return editor.OnSceneInput(camera, scene, viewport, ray, default, hover);
        }

        Expect(TileTools.NeedsAtlas(map), "unconfigured new layer");
        Frame(0, 0, KeyCode.B);
        Frame(0, 0, hold: true);
        Frame(0, 0);
        Expect(!editor.SuppressesTransformGizmo && map.CellCount == 0, "blank layer accepted a hidden starter stamp");
        // Script-generated levels using the built-in atlas must remain editable.
        map.SetCell(300, 300, 1);
        Expect(!TileTools.NeedsAtlas(map), "existing procedural layer");
        Frame(0, 0, KeyCode.B, hover: false);
        Expect(!editor.SuppressesTransformGizmo, "shortcut outside viewport");
        Frame(0, 0, KeyCode.B);
        Expect(editor.SuppressesTransformGizmo && TileTools.Tool == TileTool.Paint, "B");
        int start = map.CellCount;
        int events = 0;
        void Changed(int x, int y, int before, int after) => events++;
        map.CellChanged += Changed;
        var preview = new TilePreview();
        var gesture = new TileGesture();
        preview.Prepare(map, gesture, -1, 31);
        Expect(preview.TryTile(-1, 31, out int first) && first == 0 && events == 0 && map.CellCount == start, "hover mutated map");
        Expect(Frame(-1, 31, hold: true) && Frame(-1, 31), "pointer capture");
        preview.Prepare(map, gesture, 0, 31);
        Expect(preview.TryTile(-1, 31, out int edge) && preview.TryTile(0, 31, out int next)
            && edge == 2 && next == 8 && events == 1, "edge preview across chunk");
        Frame(0, 31, hold: true);
        Frame(0, 31);
        Expect(map.GetTileIndex(-1, 31) == edge, "edge preview vs commit");
        map.CellChanged -= Changed;
        var collider = map.AddComponent<TilemapCollider2D>();
        collider.DrawGizmosSelected();
        Expect(collider.ChunkCount == 3 && collider.ShapeCount == 0, "edit preview without physics");
        Frame(0, 31, KeyCode.ShiftLeft, true);
        Frame(0, 31);
        Expect(map.GetCell(0, 31) == 0 && map.GetTileIndex(-1, 31) == 0, "shift erase");
        Expect(collider.ProcessTilemapChanges() == 1 && collider.ChunkCount == 2, "erase preview");
        Frame(-1, 31, KeyCode.D);
        Frame(-1, 31, hold: true);
        Frame(-1, 31);
        Expect(map.CellCount == start, "D");
        Frame(4, -1, KeyCode.U);
        Expect(TileTools.Tool == TileTool.Erase && TileTools.Mode == TileMode.Box, "D + U");
        Frame(4, -1, KeyCode.B);
        Frame(4, -1, hold: true);
        Frame(2, 1, hold: true);
        Expect(map.CellCount == start, "early box write");
        Frame(2, 1);
        Expect(map.CellCount == start + 9 && map.GetTileIndex(3, 0) == 46, "U reverse box");
        TileTools.Terrain(2);
        Frame(3, 0, KeyCode.G);
        Frame(3, 0, hold: true);
        Frame(3, 0);
        Expect(map.GetCell(2, 1) == 2 && map.GetCell(4, -1) == 2, "G connected fill");
        Frame(0, 0, KeyCode.B);
        foreach (var key in new[] { KeyCode.SuperLeft, KeyCode.ControlLeft })
        {
            TileTools.Terrain(3);
            Frame(3, 0, key, true);
            Frame(3, 0, key);
            Expect(TileTools.Value == 2 && map.GetCell(3, 0) == 2, "temporary pick");
        }

        Frame(0, 0, KeyCode.P);
        TileTools.Atlas(map, 1, 1, 0, 0);
        Frame(30, 3, hold: true);
        Frame(33, 3, hold: true);
        Frame(33, 3);
        Expect(map.GetCell(30, 3) == ~0 && map.GetCell(31, 2) == ~9 && map.GetCell(32, 3) == ~0 &&
            map.GetCell(33, 2) == ~9 && map.GetCell(34, 3) == 0, "aligned atlas stamp drag");
        Frame(31, 2, KeyCode.I);
        Frame(31, 2, hold: true);
        Frame(30, 3);
        Expect(TileTools.Width == 2 && TileTools.Height == 2 && TileTools.Tool == TileTool.Paint, "I pick rectangle");
        Frame(-6, 0, KeyCode.U);
        Frame(-6, 0, hold: true);
        Frame(-4, -2);
        Expect(map.GetCell(-5, -1) == ~9 && map.GetCell(-4, -2) == ~0, "cropped repeating box");
        Frame(-6, 0, KeyCode.ShiftLeft, true);
        Frame(-4, -2, KeyCode.ShiftLeft);
        Expect(map.GetCell(-6, 0) == 0 && map.GetCell(-4, -2) == 0, "Shift box erase");
        // Unity applies Shift to Box at release, even when it was pressed mid-drag.
        Frame(30, 3, hold: true);
        Frame(31, 2, KeyCode.ShiftLeft);
        Expect(map.GetCell(30, 3) == 0 && map.GetCell(32, 3) != 0, "late Shift box erase");
        Frame(3, 0, KeyCode.D);
        Expect(TileTools.Mode == TileMode.Box, "switching to eraser lost box");
        Frame(3, 0, KeyCode.P);
        TileTools.Atlas(map, 0, 0, 1, 1);
        Expect(TileTools.Tool == TileTool.Erase, "palette switched off eraser");
        Frame(4, -1, KeyCode.ShiftLeft, true);
        Frame(3, 1, KeyCode.ShiftLeft, true);
        Expect(map.GetCell(4, -1) == 2, "premature erase");
        Expect(Frame(3, 1) && TileTools.Tool == TileTool.Erase && map.GetCell(4, -1) == 0 &&
            map.GetCell(3, 0) == 0 && map.GetCell(2, 1) == 2, "reverse eraser box");
        Frame(2, 1, KeyCode.U);
        using (var view = new EditorCamera())
        {
            foreach (bool mode2D in new[] { false, true })
            {
                view.Set2DMode(mode2D, false);
                bool Navigate() => view.ProcessInput(.016f, true, default, default, viewport.Size);
                var initial = view.Position;
                Frame(2, 1, hold: true);
                input.Middle = input.MiddleDown = true;
                input.Delta = new Float2(56, 32);
                Expect(!Frame(2, -1, hold: true) && Navigate() && view.IsNavigating && view.Position == initial,
                    "box erase intercepted middle press or camera jumped");
                input.MiddleDown = false;
                Expect(Navigate() && view.Position.X < initial.X && view.Position.Y > initial.Y, "middle pan direction");
                input.Middle = false;
                input.Delta = default;
                Navigate();
                Expect(!view.IsNavigating && Frame(2, -1) && map.GetCell(2, 1) == 2 &&
                    TileTools.Tool == TileTool.Erase && TileTools.Mode == TileMode.Box && TileTools.Enabled, "pan committed box or changed tool");
            }
        }
        Frame(2, 1, hold: true);
        Frame(2, -1, KeyCode.Escape, true);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 2, "cancel leaked selection click");
        Frame(2, 1, hold: true);
        Frame(2, -1, hold: true, hover: false);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 2, "viewport re-entry leaked selection click");
        Frame(2, 1, hold: true);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 0 && map.GetCell(2, -1) == 0, "explicit box eraser");
        Frame(32, 3, KeyCode.P);
        Frame(32, 3, hold: true);
        Expect(Frame(32, 3) && map.GetCell(33, 2) == 0, "eraser footprint");
        // Both orders select the same combination. Picking is temporary, even on
        // an empty cell or if the modifier is released before the mouse.
        map.FillRect(90, 10, 92, 11, 2);
        map.SetCell(93, 12, 2);
        map.SetCell(93, 11, 1);
        int beforePick = map.CellCount;
        foreach (var op in new[] { KeyCode.B, KeyCode.D })
        {
            Frame(90, 10, op);
            var tool = op == KeyCode.B ? TileTool.Paint : TileTool.Erase;
            foreach (var shape in new[] { KeyCode.P, KeyCode.U, KeyCode.G })
            {
                Frame(90, 10, shape);
                var mode = shape == KeyCode.P ? TileMode.Freehand : shape == KeyCode.U ? TileMode.Box : TileMode.Fill;
                Frame(90, 10, KeyCode.I);
                Frame(90, 10, hold: true);
                Frame(91, 11);
                Expect(TileTools.Tool == tool && TileTools.Mode == mode && TileTools.Width == 2 &&
                    TileTools.Height == 2 && map.CellCount == beforePick, "rectangle pick changed combination");
                Frame(90, 10, KeyCode.SuperLeft, true);
                Frame(90, 10);
                Expect(TileTools.Tool == tool && TileTools.Mode == mode && TileTools.Value == 2 &&
                    TileTools.Width == 1 && map.GetCell(90, 10) == 2, "temporary pick changed combination");
                Frame(95, 10, KeyCode.I);
                Frame(95, 10, hold: true);
                Frame(95, 10);
                Expect(TileTools.Tool == tool && TileTools.Mode == mode && TileTools.Value == 2 &&
                    map.CellCount == beforePick, "empty pick changed combination");
            }
        }
        Expect(TileTools.Eraser.Width == 2 && TileTools.Eraser.Height == 2, "pick resized eraser");
        Frame(90, 10, KeyCode.P);
        TileTools.Atlas(map, 2, 0, 2, 0);
        Expect(TileTools.Value == 2 && TileTools.Eraser.Width == 1, "resizing eraser changed brush");
        Frame(90, 10, KeyCode.I);
        Frame(90, 10, hold: true);
        Frame(92, 11);
        Expect(TileTools.Width == 3 && TileTools.Height == 2 && TileTools.Tool == TileTool.Erase,
            "sample did not update the paint stamp");
        preview.Prepare(map, gesture, 90, 10);
        Expect(preview.TryTile(90, 10, out int erased) && erased == -1 &&
            (!preview.TryTile(91, 10, out int adjacent) || adjacent != -1), "pick enlarged eraser preview");
        Frame(90, 10, hold: true);
        Frame(90, 10);
        Expect(map.CellCount == beforePick - 1 && map.GetCell(91, 10) == 2, "pick enlarged eraser");
        map.SetCell(90, 10, 2);
        Frame(90, 10, KeyCode.G);
        TileTools.Atlas(map, 0, 0, 1, 1);
        preview.Prepare(map, gesture, 90, 10);
        Expect(preview.TryTile(92, 11, out int cleared) && cleared == -1 &&
            !preview.TryTile(93, 12, out _) && map.CellCount == beforePick, "flood erase preview");
        Frame(90, 10, hold: true);
        Frame(93, 11);
        Expect(map.CellCount == beforePick - 6 && map.GetCell(93, 11) == 1 && map.GetCell(93, 12) == 2,
            "erase fill crossed different or diagonal neighbour");
        Frame(91, 10, hold: true);
        Frame(91, 10);
        Expect(map.CellCount == beforePick - 6, "erasing empty space");
        Frame(90, 10, KeyCode.B);
        Expect(TileTools.Width == 3 && TileTools.Height == 2 && TileTools.Value == 2, "erase lost sampled stamp");
        TileTools.Atlas(map, 0, 0, 1, 1);
        map.FillRect(90, 10, 92, 11, 1);
        preview.Prepare(map, gesture, 91, 10);
        Expect(preview.TryTile(90, 11, out int corner) && corner == 9, "pattern preview");
        Frame(91, 10, hold: true);
        Frame(91, 10);
        Expect(TileTools.Mode == TileMode.Fill && map.GetCell(90, 11) == ~9 && map.GetCell(91, 10) == ~0,
            "multi-tile fill after switching to paint");
        Frame(90, 10, KeyCode.P);
        Frame(0, 0, KeyCode.Escape);
        Expect(!editor.SuppressesTransformGizmo && !Frame(2, 1, hold: true) && !Frame(2, 1), "Esc");
        editor.OnDeactivate();
        CheckPanelPan(map, input);
        CheckCameraHandles(scene, input);

        var firstLayer = TilemapInspector.CreateLayer(null, "Tilemap", createGrid: true);
        var secondLayer = TilemapInspector.CreateLayer(firstLayer.GameObject, "Tilemap 1", createGrid: true);
        Expect(firstLayer.GameObject.Parent?.GetComponent<Grid>() != null &&
            firstLayer.GameObject.Parent == secondLayer.GameObject.Parent &&
            firstLayer.GetComponent<TilemapRenderer>()?.RenderMode == TilemapRenderer.Mode.Chunk &&
            secondLayer.GetComponent<TilemapRenderer>() != null, "Grid and Tilemap creation");
        var grid = firstLayer.LayoutGrid!;
        TerrainPainter.UpdateGrid(grid, new Float3(2, 3, 0), GridLayout.Isometric);
        Expect(secondLayer.LayoutGrid == grid && grid.CellToLocal(2, 0) == new Float3(2, 3, 0), "shared Grid resize");
        TerrainPainter.UpdateGrid(grid, new Float3(-1, 3, 0), GridLayout.Rectangle);
        Expect(grid.Layout == GridLayout.Isometric, "invalid Grid size accepted");
        TerrainPainter.SetYSort(firstLayer, camera, true);
        Expect(firstLayer.GetComponent<TilemapRenderer>()!.RenderMode == TilemapRenderer.Mode.Individual &&
            TerrainPainter.IsYSorted(camera), "Y Sort setup");
        TerrainPainter.SetYSort(firstLayer, camera, false);
        Expect(firstLayer.GetComponent<TilemapRenderer>()!.RenderMode == TilemapRenderer.Mode.Chunk &&
            TerrainPainter.IsYSorted(camera), "layer disabled sorting for other layers");
        firstLayer.TileSet = new TileSet();
        Expect(!TileTools.NeedsAtlas(firstLayer), "shared starter palette");
        TerrainPainter.ChangeSheet(firstLayer, default, 3, 2);
        Expect(firstLayer.Columns == 8 && firstLayer.AtlasColumns == 8, "shared palette edited as a local atlas");

        var water = new AnimatedTile { Frames = [new Tile { AtlasIndex = 2 }, new Tile { AtlasIndex = 4 }] };
        TileTools.SelectAsset(water);
        TileTools.Choose(TileMode.Freehand);
        var overlay = new TilePreview();
        overlay.Prepare(secondLayer, gesture, 1, 2);
        Expect(overlay.AssetAt(1, 2) == water && secondLayer.CellCount == 0 && !TileTools.NeedsAtlas(secondLayer),
            "dragged asset brush preview");
        gesture.Begin(secondLayer, new TileAction(TileTool.Paint), 1, 2);
        gesture.End(1, 2);
        Expect(secondLayer.GetTile(1, 2) == water, "direct asset stroke");
        TileTools.Pick(secondLayer, new TileArea(1, 2, 1, 1));
        Expect(TileTools.Hint.Contains("(1, 2)") && TileTools.Hint.Contains("Y ") &&
            TileTools.Hint.Contains(camera.GameObject.Name), "picked cell diagnostic");
        var shared = firstLayer.TileSet.Res!;
        shared.Tiles.Add(new TileData { Tile = water, Index = 9 });
        shared.Refresh();
        TileTools.SelectLayer(firstLayer);
        gesture.Begin(firstLayer, new TileAction(TileTool.Paint), 3, 4);
        gesture.End(3, 4);
        Expect(firstLayer.GetCell(3, 4) == ~9, "picked tile uses target TileSet binding");
        var oldSheet = new TileAtlasRemap(144, null, [], 144, []);
        for (int i = 0; i < 144; i++) oldSheet.Targets[i] = i;
        (oldSheet.Targets[1], oldSheet.Targets[9]) = (9, 1);
        TerrainPainter.ApplyMapping(shared, default, 8, 18, oldSheet);
        Expect(firstLayer.ResolveAtlasIndex(9) == 1 && firstLayer.GetCell(3, 4) == ~9 &&
            firstLayer.GetTile(3, 4) == water && TerrainPainter.TryImage(firstLayer, 9, null, out _, out var uv, out _, rawAtlas: true)
            && uv.X == 1 && uv.Y == 17, "shared tile identity and UV");
        shared.AtlasLayout = null;
        shared.Refresh();
        shared.Tiles[0].Tag = "water";
        TerrainPainter.PaintCosts(shared, [9, 12], 4.5f);
        Expect(shared.GetTileData(9) is { Tag: "water", MoveCost: 4.5f } && shared.GetTileData(9)!.Tile.Res == water &&
            shared.GetTileData(12)?.MoveCost == 4.5f, "painted cost overwrote metadata");
        TerrainPainter.PaintCosts(shared, [12], 0);
        Expect(shared.GetTileData(12)?.MoveCost == 0 && shared.Tiles.Count == 2, "duplicate cost entries");

        var block = TerrainPainter.MakeTerrain(firstLayer, new TileArea(1, 3, 4, 4), TerrainMode.Sides)!;
        shared.Brushes.Add(block);
        shared.Refresh();
        firstLayer.SetCell(20, 20, block.Id);
        firstLayer.SetCell(20, 19, block.Id);
        Expect(firstLayer.GetTileIndex(20, 20) == 33 && firstLayer.GetTileIndex(20, 19) == 26,
            "non-contiguous 4x4 terrain stamp row stride");
        var waterEdge = default(TerrainPainter.EdgeRule).Paint(Neighbours.East, (Neighbours)15, 3);
        TerrainPainter.PaintRules(firstLayer, block.Id, new() { [89] = waterEdge });
        firstLayer.SetCell(21, 20, 3);
        Expect(firstLayer.GetTileIndex(20, 20) == 89, "transition on a 16-tile template");
        firstLayer.SetCell(21, 20, 2);
        Expect(firstLayer.GetTileIndex(20, 20) == 33, "transition restores the original template stride");
        TerrainPainter.PaintRules(firstLayer, block.Id, new() { [89] = null });
        Expect(block.Rules.Count == 12, "erasing a transition must preserve template overrides");
        Expect(TerrainPainter.MakeTerrain(firstLayer, new TileArea(5, 17, 1, 1), TerrainMode.SidesAndCorners) == null,
            "template exceeded atlas bounds");
        var corners = TerrainPainter.MakeTerrain(firstLayer, new TileArea(1, 1, 6, 8), TerrainMode.SidesAndCorners)!;
        shared.Brushes.Add(corners);
        shared.Refresh();
        (int x, int y)[] neighbors = [(0,1), (1,0), (0,-1), (-1,0), (1,1), (1,-1), (-1,-1), (-1,1)];
        firstLayer.SetCell(30, 30, corners.Id);
        for (int mask = 0; mask < 256; mask++)
        {
            for (int bit = 0; bit < 8; bit++)
                firstLayer.SetCell(30 + neighbors[bit].x, 30 + neighbors[bit].y, (mask & (1 << bit)) != 0 ? corners.Id : 0);
            int offset = TerrainBrush.Offset(TerrainMode.SidesAndCorners, (Neighbours)mask);
            Expect(firstLayer.GetTileIndex(30, 30) == 9 + offset / 6 * 8 + offset % 6, "terrain template diagonal mask " + mask);
        }
        // Unordered corner and full-neighborhood drawings. A corner-only
        // pattern ignores the sides, and the exact override sees raw diagonals.
        var painted = TerrainPainter.PaintRules(firstLayer, 0, new()
        {
            [113] = new(Neighbours.None, (Neighbours)240),
            [17] = new(Neighbours.NorthWest, (Neighbours)240),
            [74] = new(Neighbours.NorthWest | Neighbours.East, (Neighbours)255)
        })!;
        Expect(painted.Mode == TerrainMode.Single && painted.FirstTile == 113, "unordered terrain fallback");
        firstLayer.SetCell(40, 40, painted.Id);
        for (int mask = 0; mask < 256; mask++)
        {
            for (int bit = 0; bit < 8; bit++)
                firstLayer.SetCell(40 + neighbors[bit].x, 40 + neighbors[bit].y, (mask & (1 << bit)) != 0 ? painted.Id : 0);
            int expected = mask == 130 ? 74 : (mask & 240) == 128 ? 17 : 113;
            Expect(firstLayer.GetTileIndex(40, 40) == expected, "hand-painted mask " + mask);
        }
        painted.Rules.Add(new TerrainRule { Tile = 17, CompareTo = 2, Required = Neighbours.South });
        painted.Rules.Add(new TerrainRule { Tile = 17, Variants = 2, Required = Neighbours.North });
        TerrainPainter.PaintRules(firstLayer, painted.Id, new() { [17] = null });
        Expect(painted.Rules.Count == 4 && painted.Rules[^2].CompareTo == 2 && painted.Rules[^1].Variants == 2,
            "erase only the edited connection, keep custom overrides");

        var animation = TerrainPainter.MakeAnimation(firstLayer, new TileArea(1, 2, 2, 2), 6)!;
        Expect(animation.FrameCount == 4 && animation.Frames[0] is Tile { AtlasIndex: 17 } &&
            animation.Frames[2] is Tile { AtlasIndex: 25 } && animation.FramesPerSecond == 6, "animation selection order");
        TileTools.Terrain(1);
        var settings = new SpriteImportSettings();
        Expect(TerrainPainter.Slice(128, 64, settings) == (4, 2), "default slice");
        settings.Mode = SpriteMode.Multiple;
        settings.Slices.Add(new SpriteSliceData { Rect = new SpriteRect(16, 0, 16, 32) });
        Expect(TerrainPainter.Slice(128, 64, settings) == (8, 2), "imported sprite size");
        Expect(TerrainPainter.Slice(29, 31, settings) == (1, 1), "unsliced fallback");
        settings.Slices.Clear();
        settings.Slices.Add(new SpriteSliceData { Rect = new SpriteRect(24, 0, 24, 24) });
        Expect(TerrainPainter.Slice(192, 432, settings) == (8, 18), "prefer imported 24 px slices over 16 px heuristic");
    }

    private static void CheckCameraHandles(Scene scene, BrushInput input)
    {
        using var root = new GameObject("Camera handles");
        using var actor = new GameObject("Follow target");
        using var rt = new RenderTexture(800, 600, true, [TextureImageFormat.Color4bSrgb]);
        var camera = root.AddComponent<Camera>();
        root.Transform.Position = new(0, 0, -10);
        camera.Target = rt;
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = 6;
        var follow = root.AddComponent<CameraFollow2D>();
        follow.Follow = actor;
        follow.DeadZone = new(.25f, .25f);
        scene.Add(actor);
        scene.Add(root);
        var editor = XEngine.Editor.EditorRegistries.FindSceneViewEditor(root)
            ?? throw new InvalidOperationException("Camera follow handles are not registered");
        editor.OnActivate(root);
        try
        {
            input.Key = null;
            input.Held = input.Middle = input.MiddleDown = false;
            Float2 cursor = new(400, 300);
            bool Frame(float x, float y, bool held, KeyCode? key = null)
            {
                input.Key = key;
                input.Down = held && !input.Held;
                input.Up = !held && input.Held;
                input.Held = held;
                return editor.OnSceneInput(camera, scene, new Rect(0, 0, 800, 600),
                    new Ray(new Float3(x, y, -10), Float3.UnitZ), cursor, true);
            }
            Expect(Frame(0, 0, true) && Frame(.5f, 1, true) && follow.Offset == new Float2(.5f, 1),
                "camera center drag");
            Expect(Frame(.5f, 1, false, KeyCode.Escape) && follow.Offset == Float2.Zero, "camera drag cancellation");
            Expect(Frame(0, 0, true) && Frame(-1, 2, false) && follow.Offset == new Float2(-1, 2), "camera offset commit");
            follow.Offset = default;
            camera.UpdateRenderData();
            Float2 ScreenPoint(Float3 p) => XEngine.OrigamiUI.Gizmo.GizmoUtils.WorldToScreen(
                new Rect(0, 0, 800, 600), camera.ProjectionMatrix * camera.ViewMatrix, p)!.Value;
            cursor = ScreenPoint(new Float3(1, 0, 0));
            Expect(Frame(1, 0, true) && Frame(2, 0, false) && MathF.Abs(follow.DeadZone.X - .5f) < 1e-5f,
                "camera dead zone edge drag");
            follow.UseLimits = true;
            follow.LimitMin = new(-2, -2);
            follow.LimitMax = new(2, 2);
            cursor = ScreenPoint(new Float3(2, 2, 0));
            Expect(Frame(2, 2, true) && Frame(3, 2.5f, false) && follow.LimitMax == new Float2(3, 2.5f),
                "camera limit drag");
        }
        finally
        {
            input.Down = input.Held = input.Up = false;
            input.Key = null;
            editor.OnDeactivate();
            camera.Target = null;
        }
    }

    private static void CheckPanelPan(Tilemap map, BrushInput input)
    {
        const int w = 740, h = 640;
        Selection.Select(map.GameObject);
        TileTools.Atlas(map, 0, 0, 0, 0);
        TileTools.Choose(TileTool.Paint);
        // The headless editor doesn't initialize the window's UI fonts.
        if (EditorTheme.DefaultFont is null)
        {
            using var stream = EditorApplication.GetEmbeddedResource("Inter-Regular.ttf")!;
            EditorTheme.DefaultFont = new XEngine.Scribe.FontFile(stream, XEngine.Scribe.FontSizeMode.Em);
            EditorTheme.DefaultBoldFont = EditorTheme.FontMedium = EditorTheme.DefaultFont;
            EditorTheme.SyncOrigami(0);
        }
        using var rt = new RenderTexture(w, h, true, [TextureImageFormat.Color4bSrgb]);
        using var renderer = new PaperRenderer();
        renderer.Initialize(w, h);
        renderer.SetRenderTarget(rt.frameBuffer);
        var paper = new Paper(renderer, w, h, new FontAtlasSettings());
        using var theme = EditorTheme.PushOrigami();
        using var surface = Origami.PushOffscreenSurface();
        var panel = new TerrainPainter();
        var inspector = new TilemapColliderInspector();
        var collider = map.GetComponent<TilemapCollider2D>()!;
        var rule = new TileCollisionRule { Shape = TileCollisionShape.Polygon };
        bool editing = false, controls = false, physics = false;
        void Pointer(int x, int y, PaperMouseBtn button = PaperMouseBtn.Middle, bool? down = null)
        {
            paper.SetPointerPosition(x, y);
            if (down.HasValue) paper.SetPointerState(button, x, y, down.Value, false);
            paper.BeginFrame(.016f, 1f);
            Origami.BeginFrame(paper, .016f);
            if (physics) inspector.DrawContourPhysics(paper, "test", collider, rule);
            else if (controls) inspector.DrawPolygon(paper, "test", map, 0, collider, rule);
            else if (editing) inspector.DrawPolygonCanvas(paper, "test", map, 0, collider, rule);
            else panel.OnGUI(paper, w, h);
            Origami.EndFrame(paper);
            paper.EndFrame();
        }

        try
        {
            int before = map.CellCount;
            Pointer(22, 126);
            Pointer(386, 442, down: true); // Move to the board and press in the same frame.
            Pointer(420, 146); // Crossing the atlas must not scroll it.
            Pointer(450, 410);
            Pointer(450, 410, PaperMouseBtn.Left, true);
            Pointer(450, 410, down: false);
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(map.CellCount == before && TileTools.Tool == TileTool.Paint &&
                ReferenceEquals(Selection.ActiveObject, map.GameObject), "panel pan leaked a click");
            Pointer(110, 200, down: true);
            Pointer(110, 141); // 59 px, or just under 1.5 atlas rows.
            Pointer(110, 141, down: false);
            Pointer(22, 130, PaperMouseBtn.Left, true);
            Pointer(22, 130, PaperMouseBtn.Left, false);
            Expect(TileTools.Value == ~16, "wrong tile after fractional palette pan");
            Pointer(450, 410, PaperMouseBtn.Left, true);
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(map.GetCell(0, 0) == ~16 && map.CellCount == before + 1, "paint missed panned board cell");
            TileTools.Choose(TileMode.Fill);
            TileTools.Terrain(2);
            TileTools.Choose(TileTool.Erase);
            input.Key = KeyCode.SuperLeft;
            Pointer(450, 410, PaperMouseBtn.Left, true);
            input.Key = null;
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(TileTools.Tool == TileTool.Erase && TileTools.Mode == TileMode.Fill &&
                TileTools.Value == ~16 && map.GetCell(0, 0) == ~16, "early Cmd release leaked into erase fill");
            Pointer(450, 410, PaperMouseBtn.Left, true);
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(map.GetCell(0, 0) == 0 && map.CellCount == before, "panel did not resume eraser");
            void Click(int x, int y)
            {
                Pointer(x, y);
                Pointer(x, y, PaperMouseBtn.Left, true);
                Pointer(x, y, PaperMouseBtn.Left, false);
                Pointer(x, y);
            }

            // Tabs can move when palette actions are added. Hit the actual laid-out control.
            void ClickTab(string label)
            {
                for (int i = 0; i < paper.ElementCount; i++)
                {
                    ref var tab = ref paper.GetElementData(i);
                    if (!tab.Visible || tab.Paragraph != label) continue;
                    var center = tab.LayoutRect.Center;
                    Click((int)center.X, (int)center.Y);
                    return;
                }
                throw new InvalidOperationException($"Missing palette tab: {label}");
            }

            ClickTab(TerrainPainter.Ui("碰撞", "Collider Type"));
            int initialRules = collider.Rules.Count;
            Drag(22, 130, 182, 130);
            Expect(collider.Rules.Count == initialRules + 5 && collider.Rules[^1].Shape == TileCollisionShape.Empty &&
                collider.Rules.Exists(r => r.Id == 18 && r.Source == TileCollisionSource.AtlasTile), "continuous atlas collision paint");
            ClickTab(TerrainPainter.Ui("动画砖", "Animated Tile"));
            Drag(22, 130, 102, 130);
            Expect(TileTools.Width == 3 && TileTools.Height == 1, "frame selection drag");
            Click(337, 315);
            Expect(TileTools.Asset is AnimatedTile { FrameCount: 3 } && TileTools.Mode == TileMode.Freehand &&
                ReferenceEquals(Selection.ActiveObject, map.GameObject), "create animation and resume painting");
            TileTools.Terrain(1);
            ClickTab(TerrainPainter.Ui("地形规则", "Terrain"));
            Drag(22, 130, 142, 250);
            Click(320, 315);
            Expect(map.Brushes[^1].Id == TileTools.Value && map.Brushes[^1].Mode == TerrainMode.Sides &&
                map.Brushes[^1].Rules.Count == 12, "terrain template did not return a paintable brush");
            // Pick a raw tile to start a new brush with tiles in arbitrary order.
            Click(114, 80); // Atlas
            Click(22, 130);
            ClickTab(TerrainPainter.Ui("地形规则", "Terrain"));
            Click(52, 315);  // Paint Rules
            int oldBrushes = map.Brushes.Count;
            Click(474, 139); // tile 6, no neighbors, also the fallback
            Expect(map.Brushes.Count == oldBrushes + 1 && map.Brushes[^1].FirstTile == 6, "paint fallback on atlas");
            int road = map.Brushes[^1].Id;
            Click(114, 187); // north edge of tile 9
            Click(138, 211); // east edge of tile 9
            Drag(162, 139, 210, 139); // west to east across tile 2
            Expect(map.Brushes[^1].Rules.Count == 3 && TileTools.Value == road, "one rule per painted tile");
            map.SetCell(64, 64, road);
            Expect(map.GetTileIndex(64, 64) == 6, "isolated tile");
            map.SetCell(65, 64, road);
            map.SetCell(64, 65, road);
            Expect(map.GetTileIndex(64, 64) == 9, "painted N+E turn");
            map.SetCell(64, 65, 0);
            map.SetCell(63, 64, road);
            Expect(map.GetTileIndex(64, 64) == 2, "painted horizontal road");
            Pointer(234, 139, PaperMouseBtn.Left, true);
            Pointer(265, 139);
            input.Key = KeyCode.Escape;
            Pointer(282, 139);
            input.Key = null;
            Pointer(282, 139, PaperMouseBtn.Left, false);
            Expect(map.Brushes[^1].Rules.Count == 3, "cancel pending rule stroke");
            Click(426, 139); // same pattern under construction must not delete tile 2
            Click(378, 139);
            Expect(map.GetTileIndex(64, 64) == 5 && map.Brushes[^1].Rules.Count == 4, "newest duplicate wins");
            Pointer(402, 139, PaperMouseBtn.Right, true);
            Pointer(402, 139, PaperMouseBtn.Right, false);
            Expect(map.GetTileIndex(64, 64) == 2 && map.Brushes[^1].Rules.Count == 3, "delete reveals previous rule");
            Pointer(162, 139, PaperMouseBtn.Right, true);
            Pointer(162, 139, PaperMouseBtn.Right, false);
            Expect(map.GetTileIndex(64, 64) == 6, "missing pattern uses fallback");
            map.SetCell(63, 64, 0);
            Expect(map.GetTileIndex(64, 64) == 2, "erase one direction only");
            map.SetCell(64, 64, 0);
            map.SetCell(65, 64, 0);
            Click(384, 315); // Paint Map
            Expect(TileTools.Value == road && TileTools.Tool == TileTool.Paint, "resume painting edited terrain");
            // Reopen the same brush with its last-used directions. Erasing a
            // side on a different tile must not change that tile's corner bits.
            TerrainPainter.PaintRules(map, road, new()
            {
                [3] = new(Neighbours.NorthWest | Neighbours.East, (Neighbours)255),
                [4] = new(Neighbours.West, (Neighbours)15)
            });
            Click(114, 80);
            ClickTab(TerrainPainter.Ui("地形规则", "Terrain"));
            Click(52, 315);
            Pointer(282, 139, PaperMouseBtn.Right, true);
            Pointer(282, 139, PaperMouseBtn.Right, false);
            var diagonal = map.Brushes[^1].Rules[0];
            Expect(map.Brushes.Count == oldBrushes + 1 && diagonal.Tile == 3 &&
                diagonal.Required == Neighbours.NorthWest && (int)diagonal.Forbidden == 127, "mixed-mode edge erase");
            ClickTab(TerrainPainter.Ui("地形规则", "Terrain"));
            Click(52, 315);
            Click(282, 115); // NE corner of tile 3
            Expect(map.Brushes[^1].Rules[0].Required == (Neighbours.NorthWest | Neighbours.NorthEast),
                "edit an existing terrain by painting a corner");
            // Peer chips are independent of the center brush. A brand new
            // transition leaves untouched directions open, including same-terrain neighbors.
            Click(491, 346); // Water (3)
            Click(498, 211); // east of tile 14
            Click(399, 346); // Sand (2)
            Click(498, 187); // NE corner of tile 14
            Click(191, 346); // empty
            Click(450, 211); // west
            var bank = map.Brushes[^1].Rules[0];
            Expect(bank.Tile == 14 && bank.Terrains.East == 3 && bank.Terrains.NorthEast == 2 &&
                bank.Terrains.West == TerrainNeighbours.Empty && bank.Terrains.North == TerrainNeighbours.Any &&
                TileTools.Value == road, "mixed terrain brush and center selection");
            map.SetCell(95, 95, road);
            map.SetCell(96, 95, 3);
            map.SetCell(96, 96, 2);
            map.SetCell(95, 96, road);
            Expect(map.GetTileIndex(95, 95) == 14, "three-way transition across chunk corner");
            map.SetTile(94, 95, 0);
            Expect(map.GetTileIndex(95, 95) != 14, "an explicit tile is not empty");
            map.SetCell(94, 95, 0);
            input.Key = KeyCode.AltLeft;
            Click(498, 211); // sample water
            input.Key = null;
            Click(570, 211); // east of tile 15, a less specific bank
            Expect(map.GetTileIndex(95, 95) == 14, "broad transition hid a specific bend");
            map.SetCell(96, 96, 3);
            Expect(map.GetTileIndex(95, 95) == 15, "sampled terrain or fallback mismatch");
            Pointer(498, 187, PaperMouseBtn.Right, true);
            Pointer(498, 187, PaperMouseBtn.Right, false);
            Expect(map.GetTileIndex(95, 95) == 14, "erase only the corner");
            Click(245, 346); // Any
            Click(450, 211);
            map.SetCell(94, 95, 1);
            Expect(map.GetTileIndex(95, 95) == 14, "wildcard on named transition");
            Click(498, 211); // remove the last requirement, revealing the older bank
            Expect(map.GetTileIndex(95, 95) == 15 && !map.Brushes[^1].Rules.Exists(item => item.Tile == 14),
                "removing the last constraint left an unconditional rule");
            map.SetCell(94, 95, 0);
            map.SetCell(95, 95, 0);
            map.SetCell(96, 95, 0);
            map.SetCell(96, 96, 0);
            map.SetCell(95, 96, 0);
            TileTools.Terrain(1);
            editing = true;
            collider.Rules.Add(rule);
            Pointer(88, 8);
            Pointer(88, 8, PaperMouseBtn.Left, true);
            Pointer(88, 8, PaperMouseBtn.Left, false);
            Expect(rule.Points.Length == 5, "insert polygon vertex");
            Pointer(88, 8, PaperMouseBtn.Left, true);
            Pointer(88, 44);
            Pointer(88, 88);
            Pointer(88, 88, PaperMouseBtn.Left, false);
            Expect(rule.Points[3] == new Float2(.5f, .5f) && rule.IsValidPolygon(), "drag polygon vertex");
            Pointer(88, 88, PaperMouseBtn.Right, true);
            Pointer(88, 88, PaperMouseBtn.Right, false);
            Expect(rule.Points.Length == 4, "remove polygon vertex");

            void Drag(int x, int y, int endX, int endY)
            {
                Pointer(x, y);
                Pointer(x, y, PaperMouseBtn.Left, true);
                Pointer((x + endX) / 2, (y + endY) / 2);
                Pointer(endX, endY);
                Pointer(endX, endY, PaperMouseBtn.Left, false);
            }

            inspector.SelectContour(rule, 0, PolygonTool.Redraw);
            Drag(8, 8, 88, 168);
            Expect(rule.Points[2] == new Float2(.5f, 1), "redraw primary");
            inspector.SelectContour(rule, 0, PolygonTool.AddSolid);
            Drag(168, 168, 104, 8);
            Expect(rule.ContourCount == 2 && rule.IsValidPolygon(), "draw second solid");
            inspector.SelectContour(rule, 1, PolygonTool.AddHole);
            Drag(120, 48, 152, 128);
            Expect(rule.ContourCount == 3 && rule.AdditionalContours[1].IsHole && rule.IsValidPolygon(), "draw hole");
            Drag(120, 48, 120, 88);
            Expect(rule.GetContourPoints(2)[3] == new Float2(.7f, .5f) && rule.GetContourPoints(1)[3].Y == 1
                && rule.Points[3].Y == 1, "edit only the active hole");
            controls = true;
            Pointer(400, 400);
            Pointer(400, 400);
            controls = false;
            physics = true;
            int row = (int)Origami.Current.Metrics.RowHeight + 12;
            Pointer(600, row);
            Pointer(600, row, PaperMouseBtn.Left, true);
            Pointer(600, row, PaperMouseBtn.Left, false);
            Expect(rule.GetContourPhysics(2).Platform == TilePlatformMode.OneWay &&
                rule.GetContourPhysics(1).Platform == TilePlatformMode.Inherit &&
                rule.PrimaryPhysics.Platform == TilePlatformMode.Inherit, "one-way applies only to the selected wall");
            physics = false;
            inspector.RemoveContour(collider, rule);
            Expect(rule.ContourCount == 2 && rule.IsValidPolygon(), "remove hole");
            inspector.SelectContour(rule, 1);
            inspector.RemoveContour(collider, rule);
            Expect(rule.ContourCount == 1 && rule.IsValidPolygon(), "remove second solid");

            // A script or a list edit can leave too few points. Only reset should be available.
            rule.Points = [new(0, 0), new(1, 0)];
            Pointer(88, 168);
            Pointer(88, 168, PaperMouseBtn.Left, true);
            Pointer(88, 168, PaperMouseBtn.Left, false);
            Expect(rule.Points.Length == 2 && !rule.IsValidPolygon(), "incomplete outline has no editable edge");
            rule.Points = null!;
            Pointer(88, 88);
            Expect(!rule.IsValidPolygon(), "missing outline");
        }
        finally
        {
            panel.OnClosed();
            paper.Canvas.Dispose();
        }
    }
}

internal class BrushInput : IInputHandler
{
    internal KeyCode? Key;
    internal bool Down, Held, Up, MiddleDown, Middle;
    internal Float2 Delta;
    public string Clipboard { get => ""; set { } }
    public bool IsAnyKeyDown => false;
    public Float2 MouseDelta => Delta;
    public Int2 MousePosition { get => Int2.Zero; set { } }
    public float MouseWheelDelta => 0f;
    public Int2 PrevMousePosition => Int2.Zero;

    public event Action<KeyCode, bool> OnKeyEvent { add { } remove { } }
    public event Action<MouseButton, float, float, bool, bool> OnMouseEvent { add { } remove { } }

    public char? GetPressedChar() => null;
    public string InputString => string.Empty;
    public bool GetKey(KeyCode key) => Key == key;
    public bool GetKeyDown(KeyCode key) => Key == key;
    public bool GetKeyUp(KeyCode key) => false;
    public bool GetMouseButton(int button) => button == 2 ? Middle : button == 0 && Held;
    public bool GetMouseButtonDown(int button) => button == 2 ? MiddleDown : button == 0 && Down;
    public bool GetMouseButtonUp(int button) => button == 0 && Up;
    public void SetCursorVisible(bool visible, int miceIndex = 0) { }
    public void SetCursorShape(PaperCursor shape, int miceIndex = 0) { }

    public int GetGamepadCount() => 0;
    public bool IsGamepadConnected(int gamepadIndex) => false;
    public bool GetGamepadButton(int gamepadIndex, GamepadButton button) => false;
    public bool GetGamepadButtonDown(int gamepadIndex, GamepadButton button) => false;
    public bool GetGamepadButtonUp(int gamepadIndex, GamepadButton button) => false;
    public Float2 GetGamepadAxis(int gamepadIndex, int axisIndex) => Float2.Zero;
    public float GetGamepadTrigger(int gamepadIndex, int triggerIndex) => 0f;
    public void SetGamepadVibration(int gamepadIndex, float leftMotor, float rightMotor) { }
}
