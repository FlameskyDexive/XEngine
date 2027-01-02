// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Tilemaps;
using XEngine.Vector;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static void Shapes()
{
    using var actor = new GameObject("Rotated wall");
    var wall = actor.AddComponent<ShadowCaster2D>();
    wall.Size = new(2, 1);
    wall.Transform.Rotation = Quaternion.FromEuler(0, 0, 90);
    wall.Transform.LocalScale = new(-2, 1, 1);
    wall.GetWorldAabb(out var min, out var max);
    Check(MathF.Abs(min.X + .5f) < .001f && MathF.Abs(max.Y - 2) < .001f, "rotated box");
    Check(wall.Occludes(new(-2, 1), new(2, 1)) && !wall.Occludes(new(-2, 1), default), "outside only");
    wall.SelfShadows = true;
    Check(wall.Occludes(new(-2, 1), default), "self shadow");
    wall.Transform.Rotation = Quaternion.Identity;
    wall.Transform.LocalScale = new(1, 1, 1);
    wall.Shape = ShadowShape2D.Polygon;
    wall.Points = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
    wall.AdditionalPaths = [[new(-1,-1), new(1,-1), new(1,1), new(-1,1)]];
    Check(!wall.Occludes(default, new(.5f, 0)) && wall.Occludes(default, new(3, 0)), "hole");
    wall.Shape = ShadowShape2D.Collider;
    var box = actor.AddComponent<BoxCollider2D>();
    box.Offset = new(2, 0);
    Check(wall.BakePolygon() && wall.Points[0].X > 0 && wall.AdditionalPaths.Count == 0, "collider bake");
    var renderer = actor.AddComponent<SpriteRenderer>();
    using var sprite = new Sprite { Rect = new(0, 0, 100, 100), PhysicsShape = [[new(0,0), new(1,0), new(1,1)]] };
    renderer.Sprite = sprite;
    renderer.FlipX = true;
    wall.Shape = ShadowShape2D.Sprite;
    Check(wall.BakePolygon() && wall.Points[1].X == -1 && sprite.PhysicsShape[0][1].X == 1, "sprite flip and independent bake");
    var light = actor.AddComponent<Light2D>();
    light.LightType = Light2DType.Spot;
    light.RenderingLayers = RenderingLayerMask.Default;
    Check(light.EvaluateAt(new(1, 0, 0)).R > 0 && light.EvaluateAt(new(-1, 0, 0)).R == 0 &&
        light.EvaluateAt(new(1, 0, 0), RenderingLayerMask.FromIndex(1)).R == 0, "spot and receiver mask");
    Console.WriteLine("PASS transformed shapes, holes, self, collider/sprite bake, spot & receiver");
}

static void Chunks()
{
    using var scene = new Scene();
    var layer = new GameObject("Walls");
    var map = layer.AddComponent<Tilemap>();
    using var set = new TileSet { Tiles = [new() { Index = 0, Occlusion = TileOcclusion.FullCell }] };
    map.TileSet = set;
    var walls = layer.AddComponent<TilemapShadowCaster2D>();
    scene.Add(layer);
    scene.Enable();
    var shapes = new List<ShadowGeometry2D>();
    int Collect()
    {
        shapes.Clear();
        walls.CollectShadows(shapes);
        return walls.EdgeCount;
    }
    map.FillRect(-128, -128, 127, 127, ~0);
    Check(Collect() == 32 && walls.RebuiltChunks == 64, $"full map: edges={walls.EdgeCount} rebuilt={walls.RebuiltChunks}");
    Check(Collect() == 32 && walls.RebuiltChunks == 0, "cache");
    map.SetCell(-1, 0, 0);
    Check(Collect() == 36 && walls.RebuiltChunks == 4, "negative corner edit");
    map.SetTile(-1, 0, 0);
    Check(Collect() == 32, "close seam");
    map.SetCell(10, 10, 0);
    Check(Collect() == 36 && walls.RebuiltChunks == 1, "local edit");
    for (int i = 0; i < 1000; i++) Collect();
    long bytes = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 10000; i++) Collect();
    bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
    Console.WriteLine($"PASS 256x256 walls, negative seams, 10000 idle collections: {bytes} B");
    Check(bytes == 0, "idle shadow collection allocated");
    for (int i = 0; i < 10000; i++)
    {
        bool open = (i & 1) == 0;
        map.SetCell(-1, 0, open ? 0 : ~0);
        Check(Collect() == (open ? 40 : 36) && walls.RebuiltChunks == 4, "door seam");
    }
    Console.WriteLine("PASS 10000 door edits across chunk seams");
    map.Clear();
    map.SetTile(0, 0, 0);
    set.Tiles[0].Occlusion = TileOcclusion.FromCollision;
    set.CollisionRules = [new() { Source = TileCollisionSource.AtlasTile, Id = 0, Shape = TileCollisionShape.SlopeUpLeft }];
    set.Refresh();
    Check(Collect() == 3, "collision slope");
    set.Tiles[0].Occlusion = TileOcclusion.CustomPolygon;
    set.Tiles[0].OcclusionPoints = [new(0,0), new(.5f,1), new(1,0)];
    set.Refresh();
    Check(Collect() == 3, "custom polygon");
    set.Tiles[0].Occlusion = TileOcclusion.None;
    set.Refresh();
    Check(Collect() == 0 && map.HasTile(0, 0), "glass wall");
}

static void Metal()
{
    using var scene = new Scene();
    using var target = new RenderTexture(128, 128, true, [TextureImageFormat.Color4bSrgb]);
    using var pipeline = new StandardRenderPipeline { RendererKind = RendererKind.Renderer2D };
    var eye = new GameObject("Camera");
    var camera = eye.AddComponent<Camera>();
    eye.Transform.Position = eye.Transform.Forward * -5;
    camera.Pipeline = pipeline;
    camera.ProjectionMode = Camera.ProjectionType.Orthographic;
    camera.OrthographicSize = 8;
    camera.ClearFlags = CameraClearFlags.SolidColor;
    camera.ClearColor = Color.Black;
    camera.Target = target;
    scene.Add(eye);
    var white = Texture2D.LoadDefault(DefaultTexture.White);
    using var sprite = Sprite.CreateFullTexture(white, white.Width);
    SpriteRenderer Panel(float x, int layer)
    {
        var obj = new GameObject("Receiver");
        obj.Transform.Position = new(x, 0, 0);
        obj.Transform.LocalScale = new(4, 8, 1);
        var panel = obj.AddComponent<SpriteRenderer>();
        panel.RenderingLayers = RenderingLayerMask.FromIndex(layer);
        panel.Sprite = sprite;
        scene.Add(obj);
        return panel;
    }
    var left = Panel(-2, 0);
    var right = Panel(2, 1);
    Light2D Light(float x, Color color)
    {
        var obj = new GameObject("Point");
        obj.Transform.Position = new(x, 0, 0);
        var lamp = obj.AddComponent<Light2D>();
        lamp.Color = color;
        lamp.InnerRadius = 7;
        lamp.OuterRadius = 8;
        lamp.CastShadows = true;
        lamp.ShadowIntensity = 1;
        scene.Add(obj);
        return lamp;
    }
    var red = Light(-2, new(1f, 0f, 0f, 1f));
    var green = Light(2, new(0f, 1f, 0f, 1f));
    Light(1000, Color.White);
    var door = new GameObject("Door");
    var map = door.AddComponent<Tilemap>();
    using var set = new TileSet { Tiles = [new() { Index = 0, Occlusion = TileOcclusion.FullCell }] };
    map.TileSet = set;
    door.AddComponent<TilemapRenderer>().Enabled = false;
    door.AddComponent<TilemapShadowCaster2D>();
    door.Transform.Position = new(-.5f, -.5f, 0);
    scene.Add(door);
    scene.Enable();
    var pixels = new byte[128 * 128 * 4];
    void Frame(string name, int targets, int batches)
    {
        camera.UpdateRenderData();
        Graphics.BeginFrame();
        RenderStats.BeginFrame();
        try { camera.Render(); }
        finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
        target.MainTexture.GetData<byte>(pixels);
        var stats = RenderStats.Last;
        Console.WriteLine($"{name}: {stats.VisibleLights2D} lights, {stats.CulledLights2D} culled, {stats.LightTargets2D} targets, {stats.ShadowQuads2D} quads in {stats.ShadowBatches2D} batches. L={Pixel(32)} R={Pixel(96)}");
        Check(stats.CulledLights2D == 1 && stats.LightTargets2D == targets && stats.ShadowBatches2D == batches, name);
    }
    (int r, int g, int b) Pixel(int x, int y = 64)
    {
        int index = (128 * y + x) * 4;
        return (pixels[index], pixels[index + 1], pixels[index + 2]);
    }
    Frame("open", 1, 0);
    Check(Pixel(32) is (> 130, > 130, < 30) && Pixel(96) is (> 130, > 130, < 30), "two lit halves");
    map.SetTile(0, 0, 0);
    Frame("closed", 1, 2);
    Check(Pixel(32) is (> 130, < 30, < 30) && Pixel(96) is (< 30, > 130, < 30), "per-light shadows");
    RenderingDebugger.ActiveLightingView2D = LightingDebugView2D.LastShadowMask;
    Frame("mask debug", 1, 2);
    Check(Pixel(32) is (< 30, < 30, < 30) && Pixel(96) is (> 130, > 130, > 130), "raw shadow buffer");
    RenderingDebugger.ActiveLightingView2D = LightingDebugView2D.FirstLightGroup;
    Frame("light debug", 1, 2);
    Check(Pixel(32).r > 130 && Pixel(96).g > 130, "raw light buffer");
    RenderingDebugger.ActiveLightingView2D = LightingDebugView2D.None;
    red.ShadowLayers = RenderingLayerMask.Nothing;
    Frame("ignore wall", 1, 1);
    Check(Pixel(96).r > 130, "shadow mask");
    map.Clear();
    red.RenderingLayers = left.RenderingLayers;
    green.RenderingLayers = right.RenderingLayers;
    Frame("layers", 2, 0);
    Check(Pixel(32) is (> 130, < 30, < 30) && Pixel(96) is (< 30, > 130, < 30), "separate light targets");
    red.LightType = Light2DType.Spot;
    Frame("cone", 2, 0);
    Check(Pixel(46).r > 130 && Pixel(20).r < 30, "spot orientation");
    red.LightType = Light2DType.Point;
    red.ShadowLayers = RenderingLayerMask.Everything;
    red.RenderingLayers = RenderingLayerMask.Everything;
    var screen = new GameObject("U-shaped wall");
    var caster = screen.AddComponent<ShadowCaster2D>();
    caster.Shape = ShadowShape2D.Polygon;
    caster.Points = [new(-1,-1), new(1,-1), new(1,1), new(.5f,1), new(.5f,-.5f), new(-.5f,-.5f), new(-.5f,1), new(-1,1)];
    caster.ShadowLayers = RenderingLayerMask.Default;
    green.ShadowLayers = RenderingLayerMask.FromIndex(1);
    scene.Add(screen);
    Frame("concave", 2, 1);
    Check(Pixel(52).r > 130 && Pixel(64).r < 30 && Pixel(76).r > 130 && Pixel(96).r < 30, "concave exit/reentry");
    caster.SelfShadows = true;
    Frame("self", 2, 1);
    Check(Pixel(52).r < 30 && Pixel(76).r < 30, "self shadow");
    caster.CastsShadows = false;
    Frame("disabled caster", 2, 0);
    Check(Pixel(64).r > 130, "stale shadow target");
    Console.WriteLine("PASS Metal readback");
}

static void Stress()
{
    using var scene = new Scene();
    var lightObject = new GameObject("Viewer");
    var lamp = lightObject.AddComponent<Light2D>();
    scene.Add(lightObject);
    lamp.OuterRadius = 4;
    for (int i = 0; i < 1000; i++)
    {
        var obj = new GameObject("Wall");
        obj.AddComponent<ShadowCaster2D>();
        obj.Transform.Position = new(i % 50 * 2, i / 50 * 2, 0);
        scene.Add(obj);
    }
    scene.Enable();
    var batch = new ShadowBatch2D();
    int Project(int lights)
    {
        batch.Prepare();
        int count = 0;
        for (int i = 0; i < lights; i++)
        {
            lamp.Transform.Position = new(i * 2 + 1, 7, 0);
            count += batch.Project(lamp);
        }
        batch.Finish();
        return count;
    }
    for (int i = 0; i < 500; i++) Project(32);
    foreach (int lights in new[] { 8, 16, 32 })
    {
        int count = Project(lights);
        Check(count > lights && count < lights * 80, "spatial culling");
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 1000; i++) Project(lights);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / 1000;
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"1000 casters x {lights} lights: {count} quads, {ms:F3} ms/frame, {bytes} B/1000 iterations");
        Check(bytes == 0, "steady projection allocated");
    }
}

static void Example(Lighting2DExamples.Level level)
{
    using var scene = new Scene();
    using var target = new RenderTexture(320, 180, true, [TextureImageFormat.Color4bSrgb]);
    using var pipeline = new StandardRenderPipeline { RendererKind = RendererKind.Renderer2D };
    var eye = new GameObject("Camera");
    var camera = eye.AddComponent<Camera>();
    camera.Pipeline = pipeline;
    camera.ClearFlags = CameraClearFlags.SolidColor;
    camera.ClearColor = Color.Black;
    camera.Target = target;
    eye.AddComponent<Lighting2DExamples>().Example = level;
    scene.Add(eye);
    scene.Enable();
    scene.Update();
    camera.UpdateRenderData();
    Graphics.BeginFrame();
    RenderStats.BeginFrame();
    try { camera.Render(); }
    finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
    var stats = RenderStats.Last;
    Console.WriteLine($"{level}: {stats.VisibleLights2D} lights, {stats.ShadowQuads2D} quads, {stats.ShadowBatches2D} batches, {stats.LightTargets2D} targets");
    Check(stats.VisibleLights2D >= 2 && stats.ShadowBatches2D > 0, "sample scene");
}

Application.IsPlaying = true;
Shapes();
Chunks();
Stress();
GraphicsBackendSelection.Preferred = GraphicsBackend.Metal;
Graphics.Initialize(debug: false);
try
{
    Metal();
    Example(Lighting2DExamples.Level.Dungeon);
    Example(Lighting2DExamples.Level.Cavern);
}
finally { Graphics.FlushDeferredDisposes(); Graphics.Dispose(); }
