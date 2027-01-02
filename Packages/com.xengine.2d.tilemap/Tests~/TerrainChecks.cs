// Copy to Assets in a test project. Run with validate.py.
using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Tilemaps;
using XEngine.Vector;

/// <summary>Runtime regression probe for the installed package.</summary>
[RequireComponent(typeof(Tilemap))]
public sealed class TerrainChecks : MonoBehaviour
{
    /// <summary>Read by the CLI to distinguish a test failure from a script that did not run.</summary>
    public string Result = "not run";
    /// <summary>Work counts and managed allocations from the installed package.</summary>
    public string Metrics = "";

    /// <inheritdoc/>
    public override void Start()
    {
        var map = GetComponent<Tilemap>()!;
        try
        {
            var collider = GetComponent<TilemapCollider2D>()!;
            Expect(map.CellCount == 3 && map.GetCell(127, 10) == 27 && map.GetTileIndex(127, 10) == 103,
                "saved palette and neighbour rule");
            Expect(map.GetTileIndex(125, 10) == 0, "saved manual tile");
            CheckCollision(map, collider);
            CheckTilePhysics(map, collider);
            CheckContours(map, collider);
            CheckPackedPolygons(map, collider);
            CheckBusyMap(map, collider);
            Check(map);
            CheckUnified(map, collider);
            CheckTypeRedirects();
            CheckAnimatedTiles();
            CheckTileObjects();
            CheckPaths();
            Result = "PASS";
        }
        catch (Exception e) { Result = e.ToString(); }
        finally { map.Clear(); }
    }

    private static void CheckTypeRedirects()
    {
        foreach (var type in new[] { typeof(Tilemap), typeof(TilemapRenderer), typeof(TilemapCollider2D),
            typeof(Tile), typeof(TilePalette), typeof(AnimatedTile), typeof(GameObjectTile), typeof(RuleTile.Rule) })
            Expect(RuntimeTypeRegistry.Resolve(type.FullName + ", XEngine.Runtime") == type, "built-in " + type.Name);

        const string previous = ", XEngine.2D.Tilemap.Runtime";
        Expect(RuntimeTypeRegistry.Resolve("XEngine.Tilemaps.TerrainTilemap" + previous) == typeof(Tilemap), "legacy map");
        Expect(RuntimeTypeRegistry.Resolve("XEngine.Tilemaps.TerrainTile" + previous) == typeof(Tile), "legacy tile");
        Expect(RuntimeTypeRegistry.Resolve("XEngine.Tilemaps.AnimatedTerrainTile" + previous) == typeof(AnimatedTile), "legacy clip");
        Expect(RuntimeTypeRegistry.Resolve("XEngine.Tilemaps.PrefabTile" + previous) == typeof(GameObjectTile), "legacy prefab");
        Expect(RuntimeTypeRegistry.Resolve("XEngine.Tilemaps.NavMeshAgent2D" + previous) == typeof(NavMeshAgent2D), "legacy agent");
    }

    private static void CheckUnified(Tilemap map, TilemapCollider2D collider)
    {
        var renderer = map.GetComponent<TilemapRenderer>()!;
        var camera = Scene.Current!.FindObjectsOfType<Camera>()[0]!;
        var oldMode = camera.TransparencySort;
        var oldAxis = camera.TransparencySortAxis;
        var tile = new Tile();
        var direct = new Tile { AtlasIndex = 7 };
        var set = new TileSet();
        var palette = new TilePalette();
        var other = new GameObject("Shared layer");
        try
        {
            var brush = new GridBrush { Tile = direct };
            brush.FillHex(map, 0, 0, 1);
            Expect(map.CellCount == 7 && map.GetTile(1, -1) == direct, "engine grid brush");
            brush.Tile = null;
            brush.FillRect(map, 1, 1, -1, -1);
            Expect(map.CellCount == 0, "engine brush erase");
            var properties = new MaterialPropertyBlock();
            properties.SetFloat("_Strength", .125f);
            renderer.SetPropertyBlock(properties);
            properties.SetFloat("_Strength", 1);
            renderer.GetPropertyBlock(properties);
            Expect(renderer.HasPropertyBlock() && properties.GetFloat("_Strength") == .125f, "property block copy");
            renderer.SetPropertyBlock(null);
            Expect(!renderer.HasPropertyBlock(), "clear property block");
            var data = new TileData { Index = 5, Tile = tile, Tag = "tree", ExtraHeight = 2, MoveCost = 4, Damage = 3 };
            set.Tiles.Add(data);
            set.CollisionRules.Add(new TileCollisionRule { Source = TileCollisionSource.AtlasTile, Id = 5, Shape = TileCollisionShape.Empty });
            var second = other.AddComponent<Tilemap>();
            second.TileSet = map.TileSet = set;
            second.SetTile(0, 0, 5);
            palette.SetSize(1, 1);
            palette.SetTile(0, 0, tile);
            palette.Paint(map, -1, -32);
            Expect(map.GetTileIndex(-1, -32) == 5 && map.GetTile<Tile>(-1, -32) == tile &&
                second.GetTile(0, 0) == tile && map.GetTileData(-1, -32) == data, "shared palette and typed tile");
            map.SetTile(-1, -32, null);
            Expect(!map.HasTile(-1, -32) && map.ChunkCount == 0, "erase asset on negative chunk boundary");
            map.SetTile(0, 0, direct);
            Expect(map.GetTile(0, 0) == direct && map.GetTileIndex(0, 0) == 7, "unmapped Tile identity");
            map.SetTile(0, 0, 5);
            collider.Rules.Clear();
            collider.PassableTiles.Clear();
            collider.PassableTerrainIds.Clear();
            collider.Refresh();
            collider.ProcessTilemapChanges();
            Expect(collider.ShapeCount == 0, "shared empty collision");
            collider.Rules.Add(new TileCollisionRule { Source = TileCollisionSource.AtlasTile, Id = 5 });
            collider.Refresh();
            collider.ProcessTilemapChanges();
            Expect(collider.ShapeCount == 1, "layer overrides shared collision");
            collider.Rules.Clear();
            collider.Refresh();
            collider.ProcessTilemapChanges();
            set.CollisionRules.Clear();
            set.Refresh();
            collider.ProcessTilemapChanges();
            Expect(collider.ShapeCount == 1, "shared collision invalidation");

            camera.TransparencySort = Camera.TransparencySortMode.CustomAxis;
            camera.TransparencySortAxis = Float3.UnitY;
            map.SetTile(1, 0, tile);
            map.SetTile(1, 1, 6);
            var draws = new List<IRenderable>();
            map.OnRenderCollect(camera, draws, []);
            Expect(draws.Count == 0, "explicit renderer suppresses legacy draw");
            renderer.OnRenderCollect(camera, draws, []);
            Expect(draws.Count == 1 && renderer.GetChunkQuadCount(0, 0) == 3, "chunk batching");
            renderer.RenderMode = TilemapRenderer.Mode.Individual;
            renderer.YSortOrigin = .25f;
            data.YSortOrigin = .25f;
            set.Refresh();
            draws.Clear();
            renderer.OnRenderCollect(camera, draws, []);
            Expect(draws.Count == 2, "Y sort batches equal-depth tiles");
            int lower = draws[0].GetPosition().Y < draws[1].GetPosition().Y ? 0 : 1;
            Expect(draws[lower].GetPosition().Y == .5f && draws[1 - lower].GetPosition().Y == 1.25f, "layer and tile origins");
            draws[lower].GetRenderingData(default, out _, out var mesh, out _, out _);
            Expect(mesh.VertexCount == 8 && mesh.Vertices[0].Y == -.5f && mesh.Vertices[2].Y == 2.5f, "tall tile anchored to its cell");
            var lights = new List<IRenderableLight>();
            void Collect()
            {
                draws.Clear();
                map.OnRenderCollect(camera, draws, lights);
                renderer.OnRenderCollect(camera, draws, lights);
            }
            for (int i = 0; i < 128; i++) Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) Collect();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Expect(allocated == 0, $"unchanged Y sort collection allocated {allocated} B");
            camera.TransparencySortAxis = Float3.UnitX;
            draws.Clear();
            renderer.OnRenderCollect(camera, draws, []);
            Expect(draws.Count == 3, "other axes retain separate sort points");
        }
        finally
        {
            camera.TransparencySort = oldMode;
            camera.TransparencySortAxis = oldAxis;
            renderer.RenderMode = TilemapRenderer.Mode.Chunk;
            renderer.YSortOrigin = 0;
            map.ClearAllTiles();
            map.TileSet = default;
            other.Dispose();
            palette.Dispose();
            set.Dispose();
            tile.Dispose();
            direct.Dispose();
        }
    }

    private void CheckAnimatedTiles()
    {
        var parent = new GameObject("Animated floor");
        var texture = Texture2D.FromRgbaPixels([255, 0, 0, 255, 0, 0, 255, 255], 2, 1);
        var red = Sprite.Create(texture, new SpriteRect(0, 0, 1, 1), Float2.Zero, 1);
        var blue = Sprite.Create(texture, new SpriteRect(1, 0, 1, 1), Float2.Zero, 1);
        var water = new AnimatedTile { AnimatedSprites = [red, blue], FramesPerSecond = 2 };
        var stone = new Tile { AtlasIndex = 1 };
        var legacy = new AnimatedTile { Frames = [stone, null] };
        var spriteTile = new Tile { Sprite = red };
        var builtIn = new AnimatedTile { Frames = [spriteTile, null] };
        var set = new TileSet { Tiles = [new TileData { Index = 7, Tile = water }] };
        var time = new TimeData();
        Time.TimeStack.Push(time);
        try
        {
            var map = parent.AddComponent<Tilemap>();
            var renderer = parent.AddComponent<TilemapRenderer>();
            map.TileSet = set;
            Scene.Current!.Add(parent);
            map.SetTile(0, 0, 7);
            int changes = 0;
            map.CellChanged += (_, _, _, _) => changes++;
            var camera = Scene.Current!.FindObjectsOfType<Camera>()[0]!;
            var draws = new List<IRenderable>();
            var lights = new List<IRenderableLight>();
            float Sample()
            {
                draws.Clear();
                renderer.OnRenderCollect(camera, draws, lights);
                draws[0].GetRenderingData(default, out _, out var mesh, out _, out _);
                return mesh.UV[0].X;
            }
            Expect(map.GetAnimationFrameCount(0, 0) == 2 && Sample() == 0 && map.GetSprite(0, 0) == red, "water start");
            time.Update(.5f);
            Expect(Sample() == .5f && map.GetSprite(0, 0) == blue && map.GetAnimationFrame(0, 0) == 1, "changed water UV");
            map.AnimationFrameRate = 0;
            time.Update(1.5f);
            Expect(Sample() == .5f, "paused layer");
            map.AnimationFrameRate = .5f;
            time.Update(1);
            Expect(Sample() == 0 && changes == 0 && map.GetCell(0, 0) == ~7, "visual loop changed cells");
            water.LoopOnce = true;
            time.Update(1);
            Expect(Sample() == .5f && water.GetFrameIndex(30) == 1, "hold last frame");
            water.LoopOnce = false;
            for (int i = 0; i < 16; i++) { time.Update(1); renderer.RebuildDirtyChunks(); map.LateUpdate(); }
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) { time.Update(1); renderer.RebuildDirtyChunks(); map.LateUpdate(); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Metrics += $", 1000 animation rebuilds={bytes} B";
            Expect(bytes == 0, Metrics);
            for (int i = 0; i < 16; i++) { time.Update(1); Sample(); }
            start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) { time.Update(1); Sample(); }
            bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Metrics += $", 1000 UV submissions={bytes} B";
            // Separate any lazy engine initialization from steady render collection.
            for (int i = 0; i < 2048; i++) { time.Update(1); Sample(); }
            for (int run = 1; run <= 3; run++)
            {
                start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10000; i++) { time.Update(1); Sample(); }
                bytes = GC.GetAllocatedBytesForCurrentThread() - start;
                Metrics += $", 10000 UV round {run}={bytes} B";
            }
            map.SetTile(0, 0, legacy);
            Expect(legacy.GetFrame(0) == stone && legacy.GetFrame(1) == null, "legacy frames");
            map.AnimationFrameRate = 1;
            renderer.RebuildDirtyChunks();
            int first = renderer.GetChunkQuadCount(0, 0);
            time.Update(1);
            renderer.RebuildDirtyChunks();
            Expect(first + renderer.GetChunkQuadCount(0, 0) == 1, "blank frame");
            map.SetTile(0, 0, builtIn);
            renderer.RebuildDirtyChunks();
            first = renderer.GetChunkQuadCount(0, 0);
            time.Update(1);
            renderer.RebuildDirtyChunks();
            Expect(map.GetAnimationFrameCount(0, 0) == 2 &&
                first + renderer.GetChunkQuadCount(0, 0) == 1, "engine animated tile");
            map.SetTile(0, 0, spriteTile);
            Expect(map.GetSprite(0, 0) == red && map.GetTile(0, 0) == spriteTile, "engine sprite tile");
            map.SetTile(0, 0, stone);
            renderer.RebuildDirtyChunks();
            Expect(map.GetAnimationFrameCount(0, 0) == 0 && renderer.GetChunkQuadCount(0, 0) == 1, "static replacement");
        }
        finally
        {
            Time.TimeStack.Pop();
            parent.Dispose();
            set.Dispose();
            legacy.Dispose();
            spriteTile.Dispose();
            builtIn.Dispose();
            stone.Dispose();
            water.Dispose();
            blue.Dispose();
            red.Dispose();
            texture.Dispose();
        }
    }

    private static void CheckTileObjects()
    {
        var parent = new GameObject("Props");
        var template = new GameObject("Treasure");
        var child = new GameObject("Lid");
        child.SetParent(template, false);
        template.AddComponent<TileChestCheck>().Coins = 13;
        var prefab = new PrefabAsset { GameObjectData = Serializer.Serialize(typeof(GameObject), template) };
        var chest = new GameObjectTile { Prefab = prefab };
        var named = new GameObjectTile { PrefabName = "Legacy Chest" };
        var ordinary = new Tile { GameObject = prefab, AtlasIndex = 4 };
        var set = new TileSet { Tiles = [new TileData { Index = 5, Tile = chest }] };
        try
        {
            var grid = parent.AddComponent<Grid>();
            grid.CellSize = new Float3(2, 3, 0);
            var map = parent.AddComponent<Tilemap>();
            map.TileSet = set;
            parent.Transform.Position = new Float3(10, 2, 0);
            map.SetTile(-1, 0, 5);
            Expect(map.GetInstantiatedObject(-1, 0) == null, "premature prefab before scene activation");
            Scene.Current!.Add(parent);
            var first = map.GetInstantiatedObject(-1, 0)!;
            Expect(first != null && first.Parent == parent && first.ChildCount == 1 &&
                first.GetComponent<TileChestCheck>() is { Coins: 13, Activations: 1 } &&
                first.Transform.Position == new Float3(9, 3.5f, 0), "prefab hierarchy, script and center");
            map.SetTile(-1, 0, chest);
            map.SetTile(-2, 0, 1);
            map.RefreshAllTiles();
            set.Refresh();
            map.LateUpdate();
            Expect(map.GetInstantiatedObject(-1, 0) == first && parent.ChildCount == 1, "duplicate chest on refresh");
            map.SetTile(0, 0, ordinary);
            Expect(parent.ChildCount == 2 && map.GetInstantiatedObject(0, 0)?.Identifier != first!.Identifier, "Tile.gameObject");
            grid.CellSize = new Float3(4, 2, 0);
            map.LateUpdate();
            Expect(first!.Transform.LocalPosition == new Float3(-2, 1, 0), "grid changed");
            int saved = map.GetCell(-1, 0);
            map.SetTile(-1, 0, null);
            Expect(first.IsDisposed && parent.ChildCount == 1, "erase prefab");
            map.SetCell(-1, 0, saved);
            map.Enabled = false;
            Expect(parent.ChildCount == 0, "disabled prefabs");
            map.Enabled = true;
            Expect(parent.ChildCount == 2, "reenable exactly once");
            set.Tiles[0].Tile = default;
            set.Refresh();
            map.LateUpdate();
            Expect(map.GetInstantiatedObject(-1, 0) == null && parent.ChildCount == 1, "shared removal");
            map.ClearAllTiles();
            Expect(parent.ChildCount == 0, "clear prefab layer");
            map.SetTile(1, 2, named);
            Expect(map.GetInstantiatedObject(1, 2)?.Name == "Legacy Chest", "engine object tile");
            map.SetTile(1, 2, null);
            Expect(parent.ChildCount == 0, "clear engine object tile");
        }
        finally
        {
            parent.Dispose();
            template.Dispose();
            prefab.Dispose();
            set.Dispose();
            named.Dispose();
            chest.Dispose();
            ordinary.Dispose();
        }
    }

    private void CheckPaths()
    {
        var floor = new GameObject("Weighted floor");
        var walker = new GameObject("Walker");
        var set = new TileSet { Tiles = [new TileData { Index = 1, MoveCost = 5 }, new TileData { Index = 2, MoveCost = 0 }] };
        var time = new TimeData();
        Time.TimeStack.Push(time);
        try
        {
            var map = floor.AddComponent<Tilemap>();
            map.TileSet = set;
            floor.Transform.Position = new Float3(3, -2, 0);
            Scene.Current!.Add(floor);
            var start = new Int2(-2, 0);
            var end = new Int2(2, 0);
            var path = new List<Int2>();
            map.FillRect(-2, 0, 2, 1, ~0);
            map.SetTile(0, 0, 1);
            Expect(map.CalculatePath(start, end, path) && path.Count == 7 && !path.Contains(Int2.Zero), "avoid high costs");
            set.Tiles[0].MoveCost = .25f;
            set.Refresh();
            Expect(map.CalculatePath(start, end, path) && path.Count == 5 && path[0] == start && path[^1] == end, "cheap water");
            map.SetTile(0, 0, 2);
            map.SetTile(0, 1, 2);
            Expect(!map.CalculatePath(start, end, path, true) && path.Count == 0, "closed wall");
            map.SetTile(0, 0, 0);
            Expect(map.CalculatePath(new(-1, 1), Int2.Zero, path, true) && path.Count == 3, "prevent corner cutting");
            map.SetTile(0, 1, 0);
            Expect(map.CalculatePath(new(-1, 1), Int2.Zero, path, true) && path.Count == 2, "clear diagonal");
            map.SetTile(0, 1, null);
            Expect(!map.IsWalkable(0, 1) && map.WorldToCell(map.GetCellCenterWorld(-2, 0)) == start, "empty or negative");
            var agent = walker.AddComponent<NavMeshAgent2D>();
            agent.Tilemap = map;
            agent.Speed = 1;
            walker.Transform.Position = map.GetCellCenterWorld(-2, 0) + Float3.UnitZ;
            var destination = map.GetCellCenterWorld(2, 0);
            Expect(agent.SetDestination(destination) && agent.HasPath && agent.RemainingDistance == 4, "initial agent path");
            time.Update(.5f);
            agent.Update();
            Expect(agent.RemainingDistance == 3.5f, "movement budget");
            agent.IsStopped = true;
            agent.Update();
            agent.IsStopped = false;
            map.SetTile(0, 0, 2);
            agent.Update();
            Expect(!agent.HasPath && agent.Velocity == Float3.Zero, "blocked while moving");
            map.SetTile(0, 0, 0);
            agent.Update();
            Expect(agent.HasPath && agent.RemainingDistance == 3, "open door and resume");
            time.Update(5);
            agent.Update();
            Expect(!agent.HasPath && walker.Transform.Position == destination + Float3.UnitZ, "arrival and Z");
            agent.StoppingDistance = .25f;
            var back = map.GetCellCenterWorld(-2, 0);
            Expect(agent.SetDestination(back), "return trip");
            agent.Update();
            Expect(!agent.HasPath && walker.Transform.Position == back + new Float3(.25f, 0, 1), "stopping distance");
            Expect(!agent.SetDestination(map.GetCellCenterWorld(0, 1)) && !agent.HasPath, "invalid target");
            Expect(agent.SetDestination(destination), "new destination");
            agent.ResetPath();
            agent.Update();
            Expect(!agent.HasPath && agent.Velocity == Float3.Zero, "cancel route");
            for (int i = 0; i < 32; i++) map.CalculatePath(start, end, path, true);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) map.CalculatePath(start, end, path, true);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Metrics += $", 1000 repeated paths={bytes} B";
            Expect(bytes == 0, Metrics);
        }
        finally
        {
            Time.TimeStack.Pop();
            floor.Dispose();
            walker.Dispose();
            set.Dispose();
        }
    }

    private void CheckCollision(Tilemap map, TilemapCollider2D collider)
    {
        bool Hit(float x, float y) => Physics2D.OverlapPoint(new Float2(x, y)) == collider;
        Expect(collider.ShapeCount == 6 && Hit(125.5f, 10.5f) && Hit(127.5f, 10.5f)
            && !Hit(128.5f, 10.5f), "saved palette and collision filters");
        var saved = collider.Rules[0];
        Expect(saved.OneWay && saved.Points[2].Y == 0.75f && saved.Material.Res is { Friction: 0.83f, Restitution: 0.25f }
            && !Hit(127.5f, 10.9f), "saved polygon, one-way and material");
        Expect(saved.ContourCount == 3 && saved.AdditionalContours[1].IsHole &&
            Hit(127.15f, 10.9f) && !Hit(127.2f, 10.2f), "saved island and hole");
        Expect(saved.PrimaryPhysics.Platform == TilePlatformMode.TwoWay &&
            saved.GetContourPhysics(1).Platform == TilePlatformMode.OneWay &&
            saved.GetContourPhysics(1).Material.Res is { Friction: .17f, Restitution: .91f } &&
            saved.GetContourPhysics(2).Platform == TilePlatformMode.TwoWay, "serialized per-contour physics");
        map.SetTile(126, 10, 9);
        Expect(collider.ProcessTilemapChanges() == 0 && !Hit(126.5f, 10.5f), "passable fixed tile");
        map.SetCell(128, 10, 0);
        Expect(map.GetTileIndex(127, 10) == 4, "saved fallback");
        Expect(collider.ProcessTilemapChanges() == 1 && Hit(127.5f, 10.9f), "atlas neighbour across chunk");
        collider.Rules.Clear();
        collider.Refresh();
        map.Clear();
        collider.LateUpdate();
        Expect(collider.ShapeCount == 0 && !Hit(125.5f, 10.5f), "clear colliders");

        map.FillRect(-32, -32, 31, 31, 1);
        Expect(collider.ProcessTilemapChanges() == 4 && collider.ShapeCount == 4, "one shape per full chunk");
        int full = collider.ShapeCount;
        map.SetCell(-10, -10, 0);
        Expect(collider.ProcessTilemapChanges() == 1 && collider.ShapeCount == 7, "single chunk hole");
        int hole = collider.ShapeCount;
        Expect(!Hit(-9.5f, -9.5f) && Hit(-8.5f, -9.5f) && Hit(-10.5f, -9.5f), "hole position");
        var ray = Physics2D.Raycast(new Float2(3.5f, 35), new Float2(0, -1), 10);
        Expect(ray.Collider == collider && Math.Abs(ray.Distance - 3) < 0.01f, "ray to merged edge");
        map.SetTile(-10, -10, 0);
        collider.LateUpdate();
        Expect(collider.ShapeCount == full && Hit(-9.5f, -9.5f), "restore fixed tile");
        map.SetCell(0, 0, 2);
        Expect(collider.ProcessTilemapChanges() == 0, "solid to solid skips physics");
        collider.Enabled = false;
        Expect(!Hit(0.5f, 0.5f), "disable");
        collider.Enabled = true;
        Expect(Hit(0.5f, 0.5f) && collider.ShapeCount == full, "re-enable");
        collider.IsTrigger = true;
        Expect(Hit(0.5f, 0.5f) && Physics2D.OverlapPoint(new Float2(0.5f, 0.5f),
            LayerMask.Everything, QueryTriggerInteraction.Ignore) == null, "trigger filter");
        collider.IsTrigger = false;

        map.Clear();
        map.SetCell(1, 1, 1);
        var grid = map.AddComponent<Grid>();
        grid.CellSize = new Float3(2, 3, 0);
        collider.LateUpdate();
        Expect(Hit(3, 4.5f) && !Hit(1.5f, 1.5f), "resized grid");
        grid.Layout = GridLayout.Isometric;
        collider.LateUpdate();
        Expect(Hit(0, 4.5f) && !Hit(0.9f, 5.7f), "isometric diamond");
        grid.Layout = GridLayout.Hexagon;
        collider.LateUpdate();
        Expect(Hit(4.5f, 4.5f) && !Hit(3.1f, 5.7f), "skewed grid");
        map.Transform.LocalScale = new Float3(-1, 2, 1);
        collider.LateUpdate();
        Expect(Hit(-4.5f, 9) && !Hit(4.5f, 4.5f), "mirrored scale");
        map.Transform.LocalScale = Float3.One;
        map.GameObject.RemoveComponent(grid);
        collider.LateUpdate();
        Expect(Hit(1.5f, 1.5f), "grid removed");
        collider.Offset = new Float2(2, -3);
        Expect(Hit(3.5f, -1.5f) && !Hit(1.5f, 1.5f), "offset");
        collider.Offset = default;
        collider.PassableTerrainIds.Add(1);
        collider.Refresh();
        collider.LateUpdate();
        Expect(!Hit(1.5f, 1.5f), "runtime passable filter");
        collider.PassableTerrainIds.Remove(1);
        collider.Refresh();
        map.Clear();
        for (int y = 0; y < 32; y++)
            for (int x = y & 1; x < 32; x += 2) map.SetCell(x, y, 1);
        collider.ProcessTilemapChanges();
        int sparse = collider.ShapeCount;
        Expect(sparse == 512 && !Hit(1.5f, .5f) && Hit(1.5f, 1.5f), "checkerboard must not bridge");
        for (int i = 0; i < 128; i++) collider.LateUpdate();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) collider.LateUpdate();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Metrics = $"Box2D: full 64x64={full}, one hole={hole}, checkerboard 32x32={sparse}, 1000 idle syncs={bytes} B";
        Expect(bytes == 0, Metrics);
        map.Clear();
        map.FillRect(-4, -1, 3, -1, 1);
        collider.ProcessTilemapChanges();
        var ball = new GameObject("Physics probe");
        ball.Transform.Position = new Float3(1.5f, 2, 0);
        var body = ball.AddComponent<Rigidbody2D>();
        ball.AddComponent<CircleCollider2D>().Radius = 0.25f;
        GameObject.Scene!.Add(ball);
        bool landed = false;
        void Land(Collision2D contact) => landed |= contact.OtherRigidbody == body;
        collider.CollisionEnter += Land;
        try
        {
            for (int i = 0; i < 90; i++) Physics2D.World.Update();
            Expect(Math.Abs(body.Position.Y - .25f) < .03f, "rigidbody rests on terrain");
            Expect(landed, "collision event on terrain");
            map.SetCell(1, -1, 0);
            collider.LateUpdate();
            for (int i = 0; i < 60; i++) Physics2D.World.Update();
            Expect(body.Position.Y < -1, "rigidbody falls through erased cell");
        }
        finally { collider.CollisionEnter -= Land; ball.Dispose(); }

        map.Clear();
    }

    private void CheckTilePhysics(Tilemap map, TilemapCollider2D collider)
    {
        bool Hit(float x, float y) => Physics2D.OverlapPoint(new Float2(x, y)) == collider;
        var polygon = new TileCollisionRule
        {
            Source = TileCollisionSource.AtlasTile, Id = 5, Shape = TileCollisionShape.Polygon,
            Points = [new(0, 0), new(0, 1), new(.25f, 1), new(.25f, .25f), new(1, .25f), new(1, 0)]
        };
        // A brush transition can affect a diagonally adjacent tile in a different chunk.
        var transition = new TerrainRule { CompareTo = 2, Required = Neighbours.NorthEast, Tile = 110 };
        map.Brushes[0].Rules.Add(transition);
        collider.Rules = [new() { Source = TileCollisionSource.AtlasTile, Id = 110, Shape = TileCollisionShape.Empty }];
        map.SetCell(-1, -1, 1);
        collider.ProcessTilemapChanges();
        Expect(Hit(-.5f, -.5f), "default terrain before diagonal");
        map.SetCell(0, 0, 2);
        Expect(collider.ProcessTilemapChanges() == 2 && !Hit(-.5f, -.5f), "negative diagonal atlas collision");
        transition.Tile = 111;
        map.Refresh();
        collider.ProcessTilemapChanges();
        Expect(Hit(-.5f, -.5f), "brush refresh updates collision");
        map.Brushes[0].Rules.Clear();
        map.Clear();
        collider.Rules = [
            new() { Id = 1, Shape = TileCollisionShape.SlopeUpRight },
            new() { Id = 2, Shape = TileCollisionShape.SlopeUpLeft }, polygon
        ];
        map.SetCell(-1, 0, 1);
        map.SetCell(0, 0, 2);
        map.SetTile(1, 0, 5);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 4 && Hit(-.2f, .6f) && !Hit(-.8f, .6f) && Hit(.2f, .6f)
            && !Hit(.8f, .6f), "opposite slopes");
        Expect(Hit(1.1f, .9f) && !Hit(1.5f, .5f) && Hit(1.9f, .1f), "concave L polygon");
        var ray = Physics2D.Raycast(new Float2(-.25f, 2), new Float2(0, -1), 4);
        Expect(ray.Collider == collider && Math.Abs(ray.Point.Y - .75f) < .01f && ray.Normal.X < -.7f
            && ray.Normal.Y > .7f, "slope normal");
        var slopeBall = new GameObject("Slope probe");
        slopeBall.Transform.Position = new Float3(-.35f, 1.3f, 0);
        var rolling = slopeBall.AddComponent<Rigidbody2D>();
        slopeBall.AddComponent<CircleCollider2D>().Radius = .1f;
        GameObject.Scene!.Add(slopeBall);
        try
        {
            for (int i = 0; i < 45; i++) Physics2D.World.Update();
            Expect(rolling.Position.X < -.8f, "ball rolls downhill");
        }
        finally { slopeBall.Dispose(); }
        map.SetCell(-1, 0, 2);
        Expect(collider.ProcessTilemapChanges() == 1 && !Hit(-.2f, .6f), "solid slope swap");
        polygon.Points = [new(0, 0), new(1, 1), new(0, 1), new(1, .2f)];
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(!polygon.IsValidPolygon() && collider.ShapeCount == 2 && !Hit(1.1f, .9f), "invalid polygon skipped");
        map.Clear();
        var ice = ScriptableObject.CreateInstance<PhysicsMaterial2D>();
        ice.Friction = 0;
        ice.Restitution = 1;
        collider.Rules = [
            new() { Id = 1, OneWay = true },
            new() { Source = TileCollisionSource.AtlasTile, Id = 6, Material = ice },
            new() { Source = TileCollisionSource.AtlasTile, Id = 7, Material = ice }
        ];
        map.FillRect(0, 0, 2, 0, 1);
        map.FillRect(3, 0, 5, 0, 2);
        map.SetTile(6, 0, 6);
        map.SetTile(7, 0, 7);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 3, "merge only matching material and platform policy");

        (float peak, float end, float rebound) Simulate(float x, float y, float velocity)
        {
            var ball = new GameObject("Platform probe");
            ball.Transform.Position = new Float3(x, y, 0);
            var body = ball.AddComponent<Rigidbody2D>();
            ball.AddComponent<CircleCollider2D>().Radius = .2f;
            GameObject.Scene!.Add(ball);
            try
            {
                body.LinearVelocity = new Float2(0, velocity);
                float peak = y, rebound = 0;
                for (int i = 0; i < 145; i++)
                {
                    Physics2D.World.Update();
                    peak = Math.Max(peak, body.Position.Y);
                    rebound = Math.Max(rebound, body.LinearVelocity.Y);
                }
                return (peak, body.Position.Y, rebound);
            }
            finally { ball.Dispose(); }
        }

        var jump = Simulate(1.5f, -1, 9);
        Expect(jump.peak > 2 && Math.Abs(jump.end - 1.2f) < .04f, "pass up and land " + jump);
        var blocked = Simulate(4.5f, -1, 9);
        Expect(blocked.peak < 0 && blocked.end < -1, "ordinary neighbour blocks jump " + blocked);
        var shortJump = Simulate(1.5f, -1, 5.8f);
        Expect(shortJump.peak < 1 && shortJump.end < -1, "short jump must fall back through " + shortJump);
        collider.Enabled = false;
        collider.Enabled = true;
        Expect(Simulate(1.5f, -1, 9).peak > 2, "one-way on initial shape after re-enable");
        var bounce = Simulate(6.5f, 3, 0);
        var ground = Simulate(4.5f, 3, 0);
        Expect(bounce.rebound > 4 && ground.rebound < .5f, "per-tile restitution " + bounce + " / " + ground);
        float Slide(float x)
        {
            var box = new GameObject("Friction probe");
            box.Transform.Position = new Float3(x, 1.2f, 0);
            var body = box.AddComponent<Rigidbody2D>();
            body.FixedRotation = true;
            box.AddComponent<BoxCollider2D>().Size = new Float2(.4f, .4f);
            GameObject.Scene!.Add(box);
            try
            {
                body.LinearVelocity = new Float2(1, 0);
                for (int i = 0; i < 30; i++) Physics2D.World.Update();
                return body.Position.X - x;
            }
            finally { box.Dispose(); }
        }
        float slippery = Slide(6.5f), rough = Slide(4.5f);
        Expect(slippery > rough + .2f, $"per-tile friction {slippery} vs {rough}");
        map.SetTile(6, 0, 8);
        Expect(collider.ProcessTilemapChanges() == 1 && Simulate(6.5f, 3, 0).rebound < .5f, "material edit");
        Metrics += $", one-way peak={jump.peak:F2} landing={jump.end:F2}, bounce={bounce.rebound:F2}, slide={slippery:F2}/{rough:F2}";
        // Widen one tile so the same dynamic probes can exercise two independent contours.
        map.Clear();
        var grid = map.AddComponent<Grid>();
        grid.CellSize = new Float3(10, 1, 0);
        var left = new TileContourPhysics { Platform = TilePlatformMode.TwoWay };
        var right = new TileContourPhysics { Material = ice, Platform = TilePlatformMode.OneWay };
        var split = new TileCollisionRule
        {
            Source = TileCollisionSource.AtlasTile, Id = 12, Shape = TileCollisionShape.Polygon,
            Points = [new(0, 0), new(.4f, 0), new(.4f, 1), new(0, 1)],
            PrimaryPhysics = left,
            AdditionalContours = [new() { Physics = right, Points = [new(.6f, 0), new(1, 0), new(1, 1), new(.6f, 1)] }]
        };
        collider.Rules = [split];
        map.SetTile(0, 0, 12);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 2 && Simulate(2, -1, 9).peak < 0 && Simulate(8, -1, 9).peak > 2,
            "different platforms on the same tile");
        var leftBounce = Simulate(2, 3, 0);
        var rightBounce = Simulate(8, 3, 0);
        float leftSlide = Slide(2), rightSlide = Slide(8);
        Expect(leftBounce.rebound < .5f && rightBounce.rebound > 4 && rightSlide > leftSlide + .2f,
            "different contour materials " + leftBounce + " / " + rightBounce);
        Metrics += $", contour bounce={leftBounce.rebound:F2}/{rightBounce.rebound:F2}, slide={leftSlide:F2}/{rightSlide:F2}";

        // Swap just the overrides. Inheritance and an explicit two-way override must
        // still work when the entire tile defaults to one-way.
        split.OneWay = true;
        left.Platform = TilePlatformMode.Inherit;
        left.Material = ice;
        right.Platform = TilePlatformMode.TwoWay;
        right.Material = default;
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(Simulate(2, -1, 9).peak > 2 && Simulate(8, -1, 9).peak < 0 &&
            Simulate(2, 3, 0).rebound > 4 && Simulate(8, 3, 0).rebound < .5f, "swap contour overrides");
        map.SetCell(0, 0, 2);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 1 && Simulate(2, -1, 9).peak < 0, "replace platform with a solid cell");
        map.SetTile(0, 0, 12);
        collider.ProcessTilemapChanges();
        collider.Enabled = false;
        collider.Enabled = true;
        Expect(Simulate(2, -1, 9).peak > 2 && Simulate(8, -1, 9).peak < 0, "rebind independent platforms");

        grid.CellSize = new Float3(10, 10, 0);
        var wall = new TileContourPhysics { Platform = TilePlatformMode.OneWay, Material = ice };
        var frame = new TileCollisionRule
        {
            Id = 1, Shape = TileCollisionShape.Polygon,
            AdditionalContours = [new() { IsHole = true, Physics = wall,
                Points = [new(.2f, .2f), new(.8f, .2f), new(.8f, .8f), new(.2f, .8f)] }]
        };
        collider.Rules = [frame];
        map.SetCell(0, 0, 1);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 8 && Physics2D.OverlapPoint(new Float2(5, 5)) == null, "wall strips keep hole empty");
        var inner = Simulate(5, 5, 0);
        var outer = Simulate(5, 13, 0);
        Expect(inner.rebound > 4 && outer.rebound < .5f, "hole material independent of exterior " + inner + " / " + outer);
        var through = Simulate(5, 5, 10);
        Expect(through.peak > 8.1f && through.peak < 9.2f && Simulate(5, -1, 9).peak < 0, "one-way inner ceiling " + through);
        map.FillRect(0, 0, 7, 0, 1);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 43 && Simulate(35, 5, 0).rebound > 4 && Simulate(35, 13, 0).rebound < .5f &&
            Simulate(35, 5, 10).peak > 8.1f && Simulate(35, -1, 9).peak < 0, "merged rails retain independent physics");
        map.SetCell(3, 0, 0);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 41 && Physics2D.Raycast(new Float2(35, 12), new Float2(0, -1), 14).Collider == null &&
            Simulate(25, 5, 0).rebound > 4 && Simulate(45, 5, 0).rebound > 4, "opening a gap preserves both neighbours");
        var waiting = new GameObject("Body already in the gap");
        waiting.Transform.Position = new Float3(35, 10.2f, 0);
        var existing = waiting.AddComponent<Rigidbody2D>();
        waiting.AddComponent<CircleCollider2D>().Radius = .2f;
        GameObject.Scene!.Add(waiting);
        try
        {
            Physics2D.World.Update();
            map.SetCell(3, 0, 1);
            collider.ProcessTilemapChanges();
            for (int i = 0; i < 50; i++) Physics2D.World.Update();
            Expect(collider.ShapeCount == 49 && Math.Abs(existing.Position.Y - 10.2f) < .04f, "inserted floor catches existing body");
        }
        finally { waiting.Dispose(); }
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 43, "refresh rejoins a patched run");
        map.FillRect(1, 0, 7, 0, 0);
        collider.ProcessTilemapChanges();
        collider.IsTrigger = true;
        Expect(collider.ShapeCount == 4 && Simulate(5, 13, 0).end < 0, "triggers ignore wall overrides without splitting");
        collider.IsTrigger = false;
        wall.Material = default;
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 8 && Simulate(5, 5, 10).peak > 8.1f && Simulate(5, 5, 0).rebound < .5f,
            "clearing only the wall material keeps the platform override");
        wall.Platform = TilePlatformMode.Inherit;
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 4 && Simulate(5, 5, 10).peak < 8 && Simulate(5, 5, 0).rebound < .5f,
            "restore inherited wall settings without extra shapes");
        frame.PrimaryPhysics.Material = ice;
        frame.AdditionalContours.Add(new TileCollisionContour {
            Points = [new(.4f, .4f), new(.6f, .4f), new(.6f, .55f), new(.4f, .55f)]
        });
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 5 && Simulate(3, 5, 0).rebound > 4 && Simulate(5, 7, 0).rebound < .5f,
            "hole inherits primary override but island uses rule defaults");
        Metrics += $", wall bounce={inner.rebound:F2}/{outer.rebound:F2}";
        // Two collinear hole floors may share a merged tessellation face.
        frame.PrimaryPhysics.Material = default;
        wall.Material = ice;
        frame.AdditionalContours[0].Points = [new(.1f, .2f), new(.4f, .2f), new(.4f, .8f), new(.1f, .8f)];
        frame.AdditionalContours[1] = new() { IsHole = true,
            Points = [new(.6f, .2f), new(.9f, .2f), new(.9f, .8f), new(.6f, .8f)] };
        collider.Refresh();
        collider.ProcessTilemapChanges();
        var firstFloor = Simulate(2.5f, 5, 0);
        var secondFloor = Simulate(7.5f, 5, 0);
        Expect(firstFloor.rebound > 4 && secondFloor.rebound < .5f && Simulate(5, 13, 0).rebound < .5f,
            "separate collinear hole floors " + firstFloor + " / " + secondFloor);
        Metrics += $", aligned floors={firstFloor.rebound:F2}/{secondFloor.rebound:F2}";
        wall.Platform = TilePlatformMode.OneWay;
        map.SetCell(0, 0, 0);
        map.FillRect(1, 0, 2, 0, 1);
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 18, "two mixed frames retain their smaller individual decomposition");
        map.SetCell(0, 0, 1);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 27 && Simulate(22.5f, 5, 0).rebound > 4 &&
            Simulate(27.5f, 5, 0).rebound < .5f, "third frame keeps both floor materials");
        map.FillRect(3, 0, 7, 0, 1);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 67 && Simulate(32.5f, 5, 10).peak > 8.1f &&
            Simulate(37.5f, 5, 10).peak < 8 && Simulate(32.5f, 13, 0).rebound < .5f,
            "mixed hole ceilings and exterior after merging");
        map.FillRect(3, 0, 7, 0, 0);
        map.SetCell(0, 0, 0);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 18 && Physics2D.OverlapPoint(new Float2(29.8f, 5)) == collider &&
            Physics2D.OverlapPoint(new Float2(5, 5)) == null, "return to two separate frames");
        map.Clear();
        map.SetCell(0, 0, 1);
        wall.Platform = TilePlatformMode.Inherit;
        // The hole is serialized before its containing solid, and that solid isn't the primary.
        frame.Points = [new(0, 0), new(.2f, 0), new(.2f, 1), new(0, 1)];
        frame.AdditionalContours.Reverse();
        frame.AdditionalContours[1] = new() { Physics = new() { Material = ice },
            Points = [new(.5f, 0), new(1, 0), new(1, 1), new(.5f, 1)] };
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(frame.GetParentSolid(1) == 2 && collider.ShapeCount == 5 && Simulate(7.5f, 5, 0).rebound > 4 &&
            Simulate(1, 13, 0).rebound < .5f, "unordered hole inherits its enclosing solid");
        CheckDenseWalls(map, collider, grid, ice);
        map.GameObject.RemoveComponent(grid);
        map.Clear();
        collider.Rules.Clear();
        collider.Refresh();
        collider.ProcessTilemapChanges();
        ice.Dispose();
    }

    private void CheckDenseWalls(Tilemap map, TilemapCollider2D collider, Grid grid, PhysicsMaterial2D ice)
    {
        bool Hit(float x, float y) => Physics2D.OverlapPoint(new Float2(x, y)) == collider;
        grid.CellSize = new Float3(1, 1, 0);
        collider.Rules = [
            new() { Id = 1, Shape = TileCollisionShape.Polygon,
                AdditionalContours = [new() { IsHole = true, Physics = new() { Platform = TilePlatformMode.OneWay, Material = ice },
                    Points = [new(.2f, .8f), new(.8f, .8f), new(.8f, .2f), new(.2f, .2f)] }] },
            // Terrain 3 is passable in the saved scene. Use 4 for the second frame.
            new() { Id = 4, Shape = TileCollisionShape.Polygon, Material = ice,
                AdditionalContours = [new() { IsHole = true, Physics = new() { Platform = TilePlatformMode.OneWay },
                    Points = [new(.4f, .1f), new(.9f, .1f), new(.9f, .6f), new(.4f, .6f)] }] }
        ];
        map.FillRect(0, 0, 31, 31, 1);
        collider.Refresh();
        collider.ProcessTilemapChanges();
        int packed = collider.ShapeCount;
        Expect(packed == 5216 && !Hit(17.5f, 16.5f) && Hit(17, 16.5f) && Hit(17.5f, 16.05f), "dense wall packing");
        Metrics += $", dense walls={packed}";
        map.FillRect(-3, 0, -1, 0, 1);
        map.FillRect(32, 0, 34, 0, 1);
        Expect(collider.ProcessTilemapChanges() == 2 && collider.ShapeCount == packed + 36, "runs stop at chunk boundaries");
        grid.CellSize = new Float3(2, 3, 0);
        collider.ProcessTilemapChanges();
        Expect(!Hit(-3, 1.5f) && Hit(-3, 2.9f) && Hit(64, 1.5f) && !Hit(65, 1.5f), "resized frame runs");
        grid.Layout = GridLayout.Isometric;
        collider.ProcessTilemapChanges();
        Expect(!Hit(15, 24) && Hit(15.45f, 23.325f), "isometric rails");
        grid.Layout = GridLayout.Hexagon;
        collider.ProcessTilemapChanges();
        Expect(!Hit(31.5f, 1.5f) && Hit(31.05f, .15f), "skewed rails");
        grid.Layout = GridLayout.Rectangle;
        grid.CellSize = new Float3(1, 1, 0);
        map.Clear();
        map.FillRect(0, 0, 2, 0, 1);
        map.FillRect(3, 0, 5, 0, 4);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 36, $"separate neighbouring styles, got {collider.ShapeCount} shapes");
        Expect(!Hit(2.3f, .5f) && Hit(3.3f, .5f) && !Hit(4.6f, .5f), "off-centre holes");
        map.FillRect(-3, 0, 34, 0, 1);
        collider.ProcessTilemapChanges();
        // Probe the interiors, both sides of dividers and the ends of rails after each batch.
        var random = new Random(482);
        for (int step = 0; step < 100; step++)
        {
            for (int i = 0; i < 1 + step % 7; i++) map.SetCell(random.Next(-3, 35), 0, random.Next(5));
            collider.ProcessTilemapChanges();
            for (int x = -3; x <= 34; x++)
            {
                int id = map.GetCell(x, 0);
                bool solid = id is 1 or 2 or 4;
                Expect(Hit(x + .5f, .5f) == (id == 2) && Hit(x + .05f, .5f) == solid &&
                    Hit(x + .3f, .5f) == (id is 2 or 4) &&
                    Hit(x + .95f, .5f) == solid && Hit(x + .5f, .05f) == solid &&
                    Hit(x + .5f, .95f) == solid, $"stale frame at {x} after batch {step}");
            }
        }
        map.Clear();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 0 && collider.ChunkCount == 0, "release all rails and dividers");
    }

    private void CheckContours(Tilemap map, TilemapCollider2D collider)
    {
        static Float2[] Rect(float l, float b, float r, float t) => [new(l, b), new(r, b), new(r, t), new(l, t)];
        bool Hit(float x, float y) => Physics2D.OverlapPoint(new Float2(x, y)) == collider;
        var rule = new TileCollisionRule
        {
            Id = 1, Shape = TileCollisionShape.Polygon, Points = Rect(0, 0, .3f, 1),
            AdditionalContours = [new() { Points = Rect(.7f, 0, 1, 1) }]
        };
        collider.Rules = [rule];
        map.SetCell(0, 0, 1);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 2 && Hit(.1f, .5f) && !Hit(.5f, .5f) && Hit(.8f, .5f), "two separate solids");
        Expect(Physics2D.Raycast(new Float2(.5f, 2), new Float2(0, -1), 3).Collider == null, "gap stays open");

        rule.Points = Rect(0, 0, 1, 1);
        var hole = new TileCollisionContour { IsHole = true, Points = Rect(.2f, .2f, .8f, .8f) };
        rule.AdditionalContours = [hole];
        collider.Refresh();
        collider.ProcessTilemapChanges();
        int frameShapes = collider.ShapeCount;
        Expect(frameShapes == 4 && Hit(.1f, .5f) && !Hit(.5f, .5f) && Hit(.9f, .5f), "hollow rectangle");
        map.SetCell(1, 0, 1);
        collider.ProcessTilemapChanges();
        map.SetCell(1, 0, 2);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 5 && Hit(1.5f, .5f) && !Hit(.5f, .5f), "replace one adjacent frame");
        map.SetCell(1, 0, 1);
        map.SetCell(1, 0, 0);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 4 && !Hit(1.5f, .5f), "batched polygon edit and erase");
        map.Transform.LocalScale = new Float3(2, 1, 1);
        collider.ProcessTilemapChanges();
        Expect(Hit(1.8f, .5f) && !Hit(1, .5f), "scaled hole");
        map.Transform.LocalScale = Float3.One;
        collider.Enabled = false;
        Expect(!Hit(.1f, .5f), "disabled frame");
        collider.Enabled = true;
        Expect(collider.ShapeCount == 4 && Hit(.1f, .5f) && !Hit(.5f, .5f), "re-enabled frame");
        var ray = Physics2D.Raycast(new Float2(.5f, .5f), new Float2(0, -1), 1);
        Expect(ray.Collider == collider && Math.Abs(ray.Point.Y - .2f) < .01f, "ray hits inner wall");
        var ball = new GameObject("Inside hole");
        ball.Transform.Position = new Float3(.5f, .6f, 0);
        var body = ball.AddComponent<Rigidbody2D>();
        ball.AddComponent<CircleCollider2D>().Radius = .08f;
        GameObject.Scene!.Add(ball);
        try
        {
            for (int i = 0; i < 60; i++) Physics2D.World.Update();
            Expect(Math.Abs(body.Position.Y - .28f) < .015f, "ball rests inside hole");
        }
        finally { ball.Dispose(); }

        // Exercise multiple holes, an island, disconnected solids, reversed winding and unordered input.
        Array.Reverse(rule.Points);
        hole.Points = Rect(.1f, .1f, .6f, .9f);
        rule.AdditionalContours = [
            new() { Points = Rect(.25f, .35f, .45f, .65f) },
            new() { IsHole = true, Points = Rect(.7f, .2f, .9f, .8f) }, hole
        ];
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(Hit(.35f, .5f) && !Hit(.15f, .5f) && !Hit(.8f, .5f) && Hit(.65f, .5f), "two holes and island");
        int complexShapes = collider.ShapeCount;
        map.SetCell(-1, -1, 1);
        Expect(collider.ProcessTilemapChanges() == 1 && collider.ShapeCount == complexShapes * 2 &&
            !Hit(-.2f, -.5f) && Hit(-.65f, -.5f), "nested outlines in negative chunk");
        map.SetCell(-1, -1, 0);
        map.SetCell(0, 0, 2);
        Expect(collider.ProcessTilemapChanges() == 2 && collider.ShapeCount == 1 && Hit(.8f, .5f), "restore solid");
        map.SetCell(0, 0, 1);
        rule.AdditionalContours = [hole];
        hole.Points = [new(.1f, .1f), new(.9f, .1f), new(.9f, .3f), new(.3f, .3f), new(.3f, .9f), new(.1f, .9f)];
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(!Hit(.2f, .6f) && !Hit(.8f, .2f) && Hit(.5f, .5f), "concave hole");
        rule.Points = Rect(0, 0, .7f, 1);
        Expect(!rule.IsValidPolygon(), "crossing edges");
        hole.Points = Rect(.8f, .2f, .9f, .5f);
        Expect(!rule.IsValidPolygon(), "hole outside");
        hole.Points = Rect(0, .2f, .3f, .5f);
        Expect(!rule.IsValidPolygon(), "touching boundaries");
        hole.Points = Rect(.1f, .1f, .4f, .4f);
        hole.IsHole = false;
        Expect(!rule.IsValidPolygon(), "nested solid without a hole");
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 0 && !Hit(.1f, .5f), "invalid contours drop stale shapes");
        Metrics += $", frame={frameShapes}, two holes + island={complexShapes}";
        map.Clear();
        collider.Rules.Clear();
        collider.Refresh();
        collider.ProcessTilemapChanges();
    }

    private void CheckPackedPolygons(Tilemap map, TilemapCollider2D collider)
    {
        static TileCollisionContour Hole(float l, float b, float r, float t) => new()
        {
            IsHole = true, Points = [new(l,b), new(r,b), new(r,t), new(l,t)]
        };
        static TileCollisionContour Octagon(float x) => new()
        {
            IsHole = true, Points = [new(x+.2f,.5f), new(x+.14f,.64f), new(x,.7f), new(x-.14f,.64f),
                new(x-.2f,.5f), new(x-.14f,.36f), new(x,.3f), new(x+.14f,.36f)]
        };
        bool Hit(float x, float y) => Physics2D.OverlapPoint(new Float2(x, y)) == collider;
        var four = new TileCollisionRule { Id = 1, Shape = TileCollisionShape.Polygon,
            AdditionalContours = [Hole(.1f,.1f,.4f,.4f), Hole(.6f,.1f,.9f,.4f),
                Hole(.1f,.6f,.4f,.9f), Hole(.6f,.6f,.9f,.9f)] };
        var notches = new TileCollisionRule { Id = 2, Shape = TileCollisionShape.Polygon,
            Points = [new(0,0), new(1,0), new(1,1), new(.8f,1), new(.7f,.5f),
                new(.6f,1), new(.4f,1), new(.3f,.5f), new(.2f,1), new(0,1)] };
        var octagons = new TileCollisionRule { Id = 4, Shape = TileCollisionShape.Polygon,
            AdditionalContours = [Octagon(.25f), Octagon(.75f)] };
        collider.Rules = [four, notches, octagons];
        map.SetCell(0, 0, 1);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 7, "isolated four-hole tile keeps the cheaper partition");
        map.FillRect(0, 0, 31, 31, 1);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 4256 && Hit(16, 15.2f) && !Hit(15.25f, 15.25f) &&
            !Hit(15.75f, 15.75f) && Hit(15.75f, 15.5f), "four holes and dividers");
        Metrics += $", four holes={collider.ShapeCount}";
        map.FillRect(0, 0, 31, 31, 2);
        collider.ProcessTilemapChanges();
        var ray = Physics2D.Raycast(new Float2(10.34f, 32.2f), new Float2(0, -1), 2);
        Expect(collider.ShapeCount == 2112 && ray.Collider == collider && Math.Abs(ray.Point.Y - 31.7f) < .003f &&
            ray.Normal.X < -.9f && ray.Normal.Y > .15f, "angled notches preserve surface normals");
        Metrics += $", notches={collider.ShapeCount}";
        map.FillRect(0, 0, 31, 31, 4);
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 8384 && !Hit(21.25f, 17.5f) && Hit(21.44f, 17.64f) &&
            !Hit(21.75f, 17.5f), "two octagonal holes");
        Metrics += $", octagons={collider.ShapeCount}";
        map.Clear();
        map.FillRect(-3, 0, 34, 0, 1);
        collider.ProcessTilemapChanges();
        var random = new Random(137);
        for (int batch = 0; batch < 80; batch++)
        {
            for (int i = 0; i <= batch % 9; i++) map.SetCell(random.Next(-3, 35), 0, random.Next(5));
            if (batch % 19 == 0) collider.Refresh();
            collider.ProcessTilemapChanges();
            for (int x = -3; x <= 34; x++)
            {
                int id = map.GetCell(x, 0);
                Expect(Hit(x + .03f, .24f) == (id is 1 or 2 or 4) &&
                    Hit(x + .97f, .66f) == (id is 1 or 2 or 4) &&
                    Hit(x + .25f, .25f) == (id is 2 or 4) && Hit(x + .3f, .93f) == (id is 1 or 4) &&
                    Hit(x + .75f, .5f) == (id is 1 or 2), $"packed polygon at {x}, batch {batch}, rule {id}");
            }
        }
        map.Clear();
        collider.ProcessTilemapChanges();
        Expect(collider.ChunkCount == 0 && collider.ShapeCount == 0, "release packed polygons");
        // A shallow but valid corner of a tessellated face. Dropping it opens
        // a gap to its neighbour even though the original outline is continuous.
        collider.Rules = [new() { Id = 1, Shape = TileCollisionShape.Polygon,
            Points = [new(.63860446f,.13419017f), new(.45961285f,.11184576f), new(1,0),
                new(.77861124f,.1460725f), new(.72058964f,.14316921f)] }];
        map.SetCell(0, 0, 1);
        map.Transform.LocalScale = new Float3(10, 10, 1);
        collider.ProcessTilemapChanges();
        Expect(Hit(5.682744f, 1.249697f) && !Hit(5.682744f, 1.26f), "preserve shallow convex corner");
        map.Transform.LocalScale = new Float3(-10, 10, 1);
        collider.ProcessTilemapChanges();
        Expect(Hit(-5.682744f, 1.249697f) && !Hit(-5.682744f, 1.26f), "mirrored shallow corner");
        map.Transform.LocalScale = Float3.One;
        map.Clear();
        collider.Rules.Clear();
        collider.Refresh();
        collider.ProcessTilemapChanges();
    }

    private void CheckBusyMap(Tilemap map, TilemapCollider2D collider)
    {
        bool Hit(float x, float y) => Physics2D.OverlapPoint(new Float2(x, y)) == collider;
        collider.Rules = [new() { Id = 1, Shape = TileCollisionShape.Polygon,
            AdditionalContours = [new() { IsHole = true,
                Points = [new(.2f,.2f), new(.8f,.2f), new(.8f,.8f), new(.2f,.8f)] }] }];
        map.FillRect(0, 0, 31, 0, 2);
        collider.ProcessTilemapChanges();
        var actors = new Rigidbody2D[33];
        for (int i = 0; i < actors.Length; i++)
        {
            var ball = new GameObject("Busy map contact");
            ball.Transform.Position = new Float3(i + .5f, i == 32 ? 6.1f : 1.1f, 0);
            actors[i] = ball.AddComponent<Rigidbody2D>();
            ball.AddComponent<CircleCollider2D>().Radius = .1f;
            GameObject.Scene!.Add(ball);
        }
        bool caught = false, stayed = false;
        void Stay(Collision2D contact) => stayed |= contact.OtherRigidbody == actors[0] && contact.ContactCount > 0;
        void Land(Collision2D contact)
        {
            if (contact.OtherRigidbody != actors[32]) return;
            caught = true;
            collider.CollisionStay += Stay;
        }
        collider.CollisionEnter += Land;
        try
        {
            Physics2D.World.Update();
            Physics2D.World.Update();
            map.SetCell(32, 5, 1);
            collider.ProcessTilemapChanges();
            Physics2D.World.Update();
            Expect(caught && stayed, "an enter callback can subscribe to stay on the same step");
            collider.CollisionStay -= Stay;
            for (int i = 0; i < 18; i++) Physics2D.World.Update();
            stayed = false;
            collider.CollisionStay += Stay;
            Physics2D.World.Update();
            Expect(stayed, "resubscribing after silent steps preserves the contact manifold");
            Expect(caught && Math.Abs(actors[32].Position.Y - 6.1f) < .02f, "edited floor catches an existing body");
            for (int i = 0; i < 32; i++)
                Expect(Math.Abs(actors[i].Position.Y - 1.1f) < .02f, "undisturbed floor contact");
        }
        finally
        {
            collider.CollisionEnter -= Land;
            collider.CollisionStay -= Stay;
            foreach (var body in actors) body.GameObject.Dispose();
        }
        Expect(collider.ShapeCount == 5 && Hit(32.1f, 5.5f) && !Hit(32.5f, 5.5f), "edited frame and hole");
        map.Transform.Position = new Float3(10, 0, 0);
        map.Transform.EulerAngles = new Float3(0, 0, 90);
        Physics2D.SyncTransforms();
        Expect(Hit(9.5f, .5f) && Hit(4.5f, 32.1f) && !Hit(4.5f, 32.5f) && !Hit(32.1f, 5.5f),
            "original and edited shapes move and rotate together");
        collider.Enabled = false;
        Expect(collider.ShapeCount == 0 && !Hit(4.5f, 32.1f), "disable releases edited shapes");
        map.Transform.Position = Float3.Zero;
        map.Transform.EulerAngles = Float3.Zero;
        collider.Enabled = true;
        Expect(collider.ShapeCount == 5 && Hit(32.1f, 5.5f), "re-enable restores edited shapes");
        map.Clear();
        collider.Rules.Clear();
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Expect(collider.ShapeCount == 0 && !Hit(32.1f, 5.5f), "clear busy map");
    }

    private static void Check(Tilemap map)
    {
        var cases = new HashSet<int>();
        (int x, int y)[] offsets = [(0,1), (1,0), (0,-1), (-1,0), (1,1), (1,-1), (-1,-1), (-1,1)];
        map.SetCell(-1, 31, 1);
        for (int raw = 0; raw <= 255; raw++)
        {
            for (int d = 0; d < 8; d++)
                map.SetCell(-1 + offsets[d].x, 31 + offsets[d].y, (raw & (1 << d)) == 0 ? 0 : 1);
            var mask = (Neighbours)raw;
            Expect(map.Connections(-1, 31, 1) == mask, "direction " + raw);
            int canonical = raw & 15;
            if ((raw & 19) == 19) canonical |= 16;
            if ((raw & 38) == 38) canonical |= 32;
            if ((raw & 76) == 76) canonical |= 64;
            if ((raw & 137) == 137) canonical |= 128;
            int index = map.GetTileIndex(-1, 31);
            Expect(index == TerrainBrush.Offset(TerrainMode.SidesAndCorners, (Neighbours)canonical), "gating");
            Expect(index is >= 0 and < 47, "index range");
            cases.Add(index);
            Expect(TerrainBrush.Offset(TerrainMode.Sides, mask) == (raw & 15), "sides");
            Expect(TerrainBrush.Offset(TerrainMode.Corners, mask) == raw >> 4, "corners");
        }
        Expect(cases.Count == 47, "47 shapes");
        var coast = new TerrainRule
        {
            Tile = 104,
            Terrains = new TerrainNeighbours
            {
                North = 2, East = 3, South = 4, West = 5,
                NorthEast = 6, SouthEast = 7, SouthWest = 8, NorthWest = 90001
            }
        };
        map.Brushes[0].Rules.Add(coast);
        var preview = new Dictionary<(int, int), int>();
        for (int i = 0; i < offsets.Length; i++)
            preview[(-1 + offsets[i].x, 31 + offsets[i].y)] = i == 7 ? 90001 : i + 2;
        Expect(map.GetTileIndex(-1, 31, preview) == 104, "eight distinct terrain IDs");
        Span<int> indices = stackalloc int[1];
        map.Brushes[0].Rules.Add(new TerrainRule { Tile = 999 });
        Expect(map.Brushes[0].GetMatchingRules(map, -1, 31, indices, preview) == 2 &&
            indices[0] == 0 && map.GetTileIndex(-1, 31, preview) == 104, "priority and truncated diagnostic buffer");
        map.Brushes[0].Rules.RemoveAt(1);
        Expect(map.Brushes[0].GetMatchingRules(map, -1, 31, indices) == 0, "layout fallback diagnostics");
        for (int i = 0; i < offsets.Length; i++)
        {
            var position = (-1 + offsets[i].x, 31 + offsets[i].y);
            int id = preview[position];
            preview[position] = 0;
            Expect(map.GetTileIndex(-1, 31, preview) == 0, "mismatch falls back to 47-tile layout");
            preview[position] = id;
        }
        for (int i = 0; i < 64; i++) map.GetTileIndex(-1, 31, preview);
        long beforeRules = GC.GetAllocatedBytesForCurrentThread();
        int checksum = 0;
        for (int i = 0; i < 1000; i++) checksum += map.GetTileIndex(-1, 31, preview);
        long ruleBytes = GC.GetAllocatedBytesForCurrentThread() - beforeRules;
        Expect(checksum == 104000 && ruleBytes == 0, "mixed terrain preview allocations " + ruleBytes);
        map.Brushes[0].Rules.Clear();
        int solid = map.GetTileIndex(-1, 31);
        map.SetCell(0, 32, 0);
        Expect(map.GetTileIndex(-1, 31) != solid, "concave corner across four chunks");
        map.SetCell(0, 32, 1);
        Expect(map.GetTileIndex(-1, 31) == solid, "repair");
        map.SetCell(0, 31, 2);
        var primary = new TerrainRule { Required = Neighbours.East, Forbidden = Neighbours.West, CompareTo = 2, Tile = 7 };
        map.Brushes[0].Rules.Add(primary);
        map.Brushes[0].Rules.Add(new TerrainRule { Tile = 12, Variants = 4 });
        Expect(map.GetTileIndex(-1, 31) == 7, "other terrain and first-match priority");
        map.SetCell(-2, 31, 2);
        int variant = map.GetTileIndex(-1, 31);
        Expect(variant >= 12 && variant < 16 && map.GetTileIndex(-1, 31) == variant, "stable variant");
        map.SetTile(-1, 31, 0);
        Expect(map.GetTileIndex(-1, 31) == 0, "manual tile zero");
        map.Brushes[0].Rules.Clear();
        map.Clear();
        map.PaintLine(-3, 0, 0, 3, 1);
        map.PaintLine(0, 3, 3, 0, 1);
        map.PaintLine(3, 0, 0, -3, 1);
        map.PaintLine(0, -3, -3, 0, 1);
        Expect(map.FloodFill(0, 0, 3, 64), "closed diagonal path");
        int count = map.CellCount;
        Expect(!map.FloodFill(10, 10, 3, 64) && map.CellCount == count, "abort open fill");
        map.FillRect(2, 2, -2, -2, 2);
        Expect(map.GetCell(-2, -2) == 2 && map.GetCell(2, 2) == 2, "reverse drag");
        map.Clear();
        Expect(map.CellCount == 0 && map.GetTileIndex(0, 0) == -1, "clear");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

/// <summary>Verifies that prefab scripts activate after placement.</summary>
public sealed class TileChestCheck : MonoBehaviour
{
    /// <summary>Value restored by the prefab serializer.</summary>
    public int Coins;
    /// <summary>Count activations on this instance.</summary>
    public int Activations;
    /// <inheritdoc/>
    public override void OnEnable() => Activations++;
}
