// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Diagnostics;
using System.Runtime.InteropServices;
using XEngine.Runtime.Resources;
using XEngine.Tilemaps;
using XEngine.Vector;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XEngine.Runtime;

namespace XEngine.Tilemaps.Benchmarks;

/// <summary>Measure edits and sustained Box2D contacts separately, without rendering.</summary>
internal static class TilemapCollisionProbe
{
    public static void Main(string[] args) => Run(args[0]);

    internal static void Run(string path)
    {
        using var csv = File.CreateText(path);
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.RuntimeIdentifier}");
        csv.WriteLine("Side,Action,Round,Iterations,NsPerOp,BytesPerOp,Gen0,Gen1");
        bool playing = Application.IsPlaying;
        Application.IsPlaying = true;
        try
        {
            foreach (int side in new[] { 1, 8, 32, 64, 256 })
            {
                var scene = new Scene();
                Scene.Load(scene);
                var layer = new GameObject("Terrain");
                var map = layer.AddComponent<Tilemap>();
                map.FillRect(0, 0, side - 1, side - 1, 1);
                var collider = layer.AddComponent<TilemapCollider2D>();
                scene.Add(layer);
                int chunks = (side + 31) / 32;
                int shapes = chunks * chunks;
                if (collider.ShapeCount != shapes)
                    throw new InvalidOperationException("Expected one live shape per full chunk.");
                map.SetCell(-1, -1, 1);
                scene.Update();
                if (collider.ShapeCount != shapes + 1)
                    throw new InvalidOperationException("LateUpdate did not publish the edit.");
                map.SetCell(-1, -1, 0);
                scene.Update();
                if (collider.ShapeCount != shapes)
                    throw new InvalidOperationException("LateUpdate did not release the erased chunk.");

                int cell = Math.Min(12, side / 2);
                void Edit()
                {
                    map.SetCell(cell, cell, 1 - map.GetCell(cell, cell));
                    collider.ProcessTilemapChanges();
                }
                void Full() { collider.Refresh(); Edit(); }

                // Warm both paths. Even counts return every run to the same solid map.
                int iterations = Math.Max(64, 4096 / shapes);
                for (int i = 0; i < iterations; i++) { Full(); Edit(); collider.LateUpdate(); }
                if (side == 1 || side == 256)
                {
                    // Let tiered compilation settle for both the empty-chunk and dense cases.
                    for (int i = 0; i < 200_000; i++) { Edit(); collider.LateUpdate(); }
                }
                for (int round = 0; round < 9; round++)
                {
                    if (round % 2 == 0) Measure("Full", Full, iterations);
                    Measure("Edit", Edit, 4096);
                    if (round % 2 != 0) Measure("Full", Full, iterations);
                    Measure("Idle", collider.LateUpdate, 65536);

                    void Measure(string name, Action action, int count)
                    {
                        Record(csv, side, name, round, action, count);
                        if (collider.ShapeCount != shapes || map.CellCount != side * side)
                            throw new InvalidOperationException("Edit left stale terrain geometry.");
                    }
                }
                if (side == 256)
                {
                    Mixed(csv, map, collider, side);
                    Contours(csv, map, collider, side);
                    PackedPolygons(csv);
                    ScatterAndStep(csv);
                    Contacts(csv, false);
                    Contacts(csv, true);
                }
            }
        }
        finally
        {
            Scene.Unload();
            Application.IsPlaying = playing;
        }
    }

    private static void Mixed(TextWriter csv, Tilemap map, TilemapCollider2D collider, int side)
    {
        var ice = ScriptableObject.CreateInstance<PhysicsMaterial2D>();
        ice.Friction = 0;
        collider.Rules = [
            new() { Id = 2, OneWay = true },
            new() { Id = 3, Material = ice },
            new() { Id = 4, Shape = TileCollisionShape.SlopeUpRight },
            new() { Id = 5, Shape = TileCollisionShape.Polygon,
                Points = [new(0, 0), new(1, 0), new(1, .3f), new(.3f, .3f), new(.3f, 1), new(0, 1)] }
        ];
        for (int y = 0; y < side; y += 32)
        {
            map.FillRect(0, y, side - 1, y, 2);
            map.FillRect(0, y + 1, side - 1, y + 1, 3);
            for (int x = 0; x < side; x += 32)
            {
                map.SetCell(x, y + 2, 4);
                map.SetCell(x + 1, y + 2, 5);
            }
        }
        collider.ProcessTilemapChanges();
        int shapes = collider.ShapeCount;
        void Edit()
        {
            map.SetCell(0, 2, map.GetCell(0, 2) == 4 ? 5 : 4);
            if (collider.ProcessTilemapChanges() != 1)
                throw new InvalidOperationException("Expected one dirty chunk for a mixed edit.");
        }
        for (int i = 0; i < 4096; i++) Edit();
        for (int round = 0; round < 9; round++)
        {
            Record(csv, side, "MixedEdit", round, Edit, 4096);
            Record(csv, side, "MixedIdle", round, collider.LateUpdate, 65536);
            if (collider.ShapeCount != shapes)
                throw new InvalidOperationException("Shape count drifted during profile swaps.");
        }
        // An atlas rule on the fully surrounded meadow tile also makes the eight neighbours
        // switch material when the central cell is removed or replaced.
        collider.Rules.Add(new TileCollisionRule { Source = TileCollisionSource.AtlasTile, Id = 46, Material = ice });
        collider.Refresh();
        collider.ProcessTilemapChanges();
        int atlasShapes = collider.ShapeCount;
        void AtlasEdit()
        {
            map.SetCell(16, 16, 1 - map.GetCell(16, 16));
            if (collider.ProcessTilemapChanges() != 1)
                throw new InvalidOperationException("Expected one dirty chunk for an interior atlas edit.");
        }
        for (int i = 0; i < 4096; i++) AtlasEdit();
        for (int round = 0; round < 9; round++)
        {
            Record(csv, side, "AtlasEdit", round, AtlasEdit, 4096);
            if (collider.ShapeCount != atlasShapes)
                throw new InvalidOperationException("Shape count drifted during atlas edits.");
        }
        ice.Dispose();
    }

    private static void Contours(TextWriter csv, Tilemap map, TilemapCollider2D collider, int side)
    {
        collider.Rules = [
            new() { Id = 6, Shape = TileCollisionShape.Polygon,
                AdditionalContours = [new() { IsHole = true, Points = [new(.2f,.2f), new(.8f,.2f), new(.8f,.8f), new(.2f,.8f)] }] },
            new() { Id = 7, Shape = TileCollisionShape.Polygon, Points = [new(0,0), new(.3f,0), new(.3f,1), new(0,1)],
                AdditionalContours = [new() { Points = [new(.7f,0), new(1,0), new(1,1), new(.7f,1)] }] }
        ];
        void Edit()
        {
            map.SetCell(16, 16, map.GetCell(16, 16) == 6 ? 7 : 6);
            if (collider.ProcessTilemapChanges() != 1) throw new InvalidOperationException("Unexpected chunk count.");
        }
        map.SetCell(16, 16, 6);
        collider.ProcessTilemapChanges();
        Measure("ContourEdit", 4096);
        var ice = ScriptableObject.CreateInstance<PhysicsMaterial2D>();
        ice.Friction = 0;
        var platform = new TileContourPhysics { Platform = TilePlatformMode.OneWay, Material = ice };
        collider.Rules[1].AdditionalContours[0].Physics = platform;
        collider.Refresh();
        collider.ProcessTilemapChanges();
        Measure("ProfileEdit", 4096);
        collider.Rules[1].AdditionalContours[0].Physics = new();
        collider.Refresh();
        map.FillRect(0, 0, 31, 31, 6);
        collider.ProcessTilemapChanges();
        if (collider.ShapeCount != 63 + 35 * 32) throw new InvalidOperationException("Expected shared frame edges.");
        Edit();
        Edit();
        Measure("DenseContourEdit", 64);
        collider.Rules[0].AdditionalContours[0].Physics = platform;
        collider.Rules[1].AdditionalContours[0].Physics = platform;
        collider.Refresh();
        collider.ProcessTilemapChanges();
        if (collider.ShapeCount != 63 + (5 * 32 + 3) * 32) throw new InvalidOperationException("Expected merged outer frames.");
        // Opening a gap replaces a frame with two columns and two new end caps.
        // Patching the gap leaves the two established runs in place.
        int packed = collider.ShapeCount;
        Edit();
        if (collider.ShapeCount != packed) throw new InvalidOperationException("Wrong count when splitting a run.");
        Edit();
        if (collider.ShapeCount != packed + 6) throw new InvalidOperationException("Expected a local patch.");
        Measure("DenseWallEdit", 512, 6);
        Physics2D.World.Update();
        Measure("DenseWallSettled", 512, 6);
        void Rebuild()
        {
            collider.Refresh();
            collider.ProcessTilemapChanges();
            Physics2D.World.Update();
        }
        Rebuild();
        if (collider.ShapeCount != packed) throw new InvalidOperationException("Refresh did not coalesce patches.");
        for (int round = 0; round < 9; round++) Record(csv, side, "DenseWallRebuild", round, Rebuild, 2);
        ice.Dispose();

        void Measure(string name, int iterations, int difference = 2)
        {
            int before = collider.ShapeCount;
            Edit();
            if (collider.ShapeCount != before - difference) throw new InvalidOperationException("Wrong contour count after swap.");
            Edit();
            for (int i = 0; i < iterations; i++) Edit();
            for (int round = 0; round < 9; round++)
            {
                Record(csv, side, name, round, Edit, iterations);
                if (collider.ShapeCount != before) throw new InvalidOperationException("Stale shapes after contour swap.");
            }
        }
    }

    private static TileCollisionRule FourHoles()
    {
        static TileCollisionContour Hole(float x, float y) => new() { IsHole = true,
            Points = [new(x,y), new(x+.3f,y), new(x+.3f,y+.3f), new(x,y+.3f)] };
        return new TileCollisionRule { Id = 1, Shape = TileCollisionShape.Polygon,
            AdditionalContours = [Hole(.1f,.1f), Hole(.6f,.1f), Hole(.1f,.6f), Hole(.6f,.6f)] };
    }

    private static void PackedPolygons(TextWriter csv)
    {
        var scene = new Scene();
        Scene.Load(scene);
        var layer = new GameObject("Packed polygons");
        var map = layer.AddComponent<Tilemap>();
        var collider = layer.AddComponent<TilemapCollider2D>();
        scene.Add(layer);
        static TileCollisionContour Octagon(float x) => new() { IsHole = true,
            Points = [new(x+.2f,.5f), new(x+.14f,.64f), new(x,.7f), new(x-.14f,.64f),
                new(x-.2f,.5f), new(x-.14f,.36f), new(x,.3f), new(x+.14f,.36f)] };
        var rule = FourHoles();
        collider.Rules = [rule];
        Run("FourHoles", 4256);
        rule.AdditionalContours = [Octagon(.25f), Octagon(.75f)];
        Run("Octagons", 8384);
        rule.AdditionalContours.Clear();
        rule.Points = [new(0,0), new(1,0), new(1,1), new(.8f,1), new(.7f,.5f),
            new(.6f,1), new(.4f,1), new(.3f,.5f), new(.2f,1), new(0,1)];
        Run("Notches", 2112);

        void Run(string name, int packed)
        {
            map.FillRect(0, 0, 31, 31, 1);
            Rebuild();
            if (collider.ShapeCount != packed) throw new InvalidOperationException($"{name} got {collider.ShapeCount} shapes.");
            for (int i = 0; i < 512; i++) Edit();
            int patched = collider.ShapeCount;
            for (int round = 0; round < 9; round++)
            {
                Record(csv, 32, name + "Edit", round, Edit, 512);
                if (collider.ShapeCount != patched) throw new InvalidOperationException("Shapes leaked after editing.");
            }
            for (int round = 0; round < 9; round++)
            {
                Record(csv, 32, name + "Rebuild", round, Rebuild, 3);
                if (collider.ShapeCount != packed) throw new InvalidOperationException("Shapes leaked after rebuilding.");
            }
        }
        void Edit()
        {
            map.SetCell(16, 16, 1 - map.GetCell(16, 16));
            collider.ProcessTilemapChanges();
        }
        void Rebuild()
        {
            collider.Refresh();
            collider.ProcessTilemapChanges();
            Physics2D.World.Update();
        }
    }

    private static void ScatterAndStep(TextWriter csv)
    {
        var scene = new Scene();
        Scene.Load(scene);
        var bodies = new Rigidbody2D[64];
        for (int i = 0; i < bodies.Length; i++)
        {
            var ball = new GameObject("Hole contact");
            ball.Transform.Position = new Float3(i % 32 + .25f, i / 32 + .2f, 0);
            bodies[i] = ball.AddComponent<Rigidbody2D>();
            ball.AddComponent<CircleCollider2D>().Radius = .1f;
            scene.Add(ball);
        }
        var layer = new GameObject("Scatter");
        var map = layer.AddComponent<Tilemap>();
        var collider = layer.AddComponent<TilemapCollider2D>();
        collider.Rules = [FourHoles()];
        map.FillRect(0, 0, 31, 31, 1);
        scene.Add(layer);
        if (collider.ShapeCount != 4256) throw new InvalidOperationException("Expected a packed four-hole map.");
        Edit(16, 16);
        Edit(16, 16);
        Step();
        int next = 0;
        for (int i = 0; i < 3 * 512; i++) VaryAndStep();
        for (int round = 0; round < 9; round++)
        {
            Record(csv, 32, "World64", round, Step, 512);
            Record(csv, 32, "VaryAndStep64", round, VaryAndStep, 512);
            if (collider.ShapeCount != 4368 || map.CellCount != 1024)
                throw new InvalidOperationException("Unexpected shape count after patching eight rows.");
            for (int i = 0; i < bodies.Length; i++)
                if (Math.Abs(bodies[i].Position.Y - (i / 32 + .2f)) > .02f)
                    throw new InvalidOperationException("Lost a contact during scatter edits.");
        }

        void Edit(int x, int y)
        {
            map.SetCell(x, y, 1 - map.GetCell(x, y));
            if (collider.ProcessTilemapChanges() != 1) throw new InvalidOperationException("Expected one dirty chunk.");
        }
        void Step()
        {
            foreach (var body in bodies) body.LinearVelocity = new Float2(0, -.4f);
            Physics2D.World.Update();
        }
        void VaryAndStep()
        {
            // Visit 256 distinct cells above the contacts, then fill them in the same order.
            int k = next++ % 256;
            Edit(k * 17 % 32, 3 + k * 7 % 256 / 32);
            Step();
        }
    }

    private static void Contacts(TextWriter csv, bool perContour)
    {
        // Both cases have 64 awake bodies and 32 one-way contacts. Only the
        // distribution of the same settings across two solids per tile changes.
        const int width = 32;
        var scene = new Scene();
        Scene.Load(scene);
        var layer = new GameObject("Platforms");
        var map = layer.AddComponent<Tilemap>();
        var collider = layer.AddComponent<TilemapCollider2D>();
        var ice = ScriptableObject.CreateInstance<PhysicsMaterial2D>();
        ice.Friction = 0;
        static TileCollisionRule Pair(int id) => new()
        {
            Id = id, Shape = TileCollisionShape.Polygon,
            Points = [new(0,0), new(.4f,0), new(.4f,1), new(0,1)],
            AdditionalContours = [new() { Points = [new(.6f,0), new(1,0), new(1,1), new(.6f,1)] }]
        };
        collider.Rules = [Pair(1), Pair(2)];
        if (perContour)
        {
            foreach (var rule in collider.Rules)
                rule.AdditionalContours[0].Physics = new() { Material = ice, Platform = TilePlatformMode.OneWay };
        }
        else
        {
            collider.Rules[1].Material = ice;
            collider.Rules[1].OneWay = true;
        }
        for (int i = 0; i < width; i++) map.SetCell(i, 0, 1 + (i & 1));
        scene.Add(layer);
        var bodies = new Rigidbody2D[width * 2];
        for (int i = 0; i < bodies.Length; i++)
        {
            var ball = new GameObject("Contact");
            ball.Transform.Position = new Float3(i / 2 + ((i & 1) == 0 ? .2f : .8f), 1.1f, 0);
            bodies[i] = ball.AddComponent<Rigidbody2D>();
            ball.AddComponent<CircleCollider2D>().Radius = .1f;
            scene.Add(ball);
        }
        if (collider.ShapeCount != bodies.Length) throw new InvalidOperationException("Expected two shapes per tile.");
        for (int i = 0; i < 4096; i++) Step();
        string name = perContour ? "ContourStep64" : "TileStep64";
        for (int round = 0; round < 9; round++) Record(csv, width, name, round, Step, 256);
        foreach (var body in bodies)
            if (Math.Abs(body.Position.Y - 1.1f) > .02f) throw new InvalidOperationException("Lost a contact.");
        ice.Dispose();

        void Step()
        {
            foreach (var body in bodies) body.LinearVelocity = new Float2(0, -.4f);
            Physics2D.World.Update();
        }
    }

    private static void Record(TextWriter csv, int side, string name, int round, Action action, int count)
    {
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++) action();
        double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
        double allocated = (GC.GetAllocatedBytesForCurrentThread() - bytes) / (double)count;
        csv.WriteLine(FormattableString.Invariant(
            $"{side},{name},{round},{count},{ns:F2},{allocated:F2},{GC.CollectionCount(0)-gen0},{GC.CollectionCount(1)-gen1}"));
    }
}
