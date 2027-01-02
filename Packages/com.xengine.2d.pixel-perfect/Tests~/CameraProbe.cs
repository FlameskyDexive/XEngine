// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

Application.IsPlaying = true;
Time.TimeStack.Push(new TimeData { DeltaTime = 1f / 60 });
try
{
    Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.RuntimeIdentifier}");
    var scene = new Scene();
    Scene.Load(scene);
    var actor = new GameObject("Hero");
    scene.Add(actor);
    var root = new GameObject("Camera");
    var camera = root.AddComponent<Camera>();
    var follow = root.AddComponent<CameraFollow2D>();
    root.Transform.Position = new(0, 0, -11);
    Check(follow.GetViewSize(800, 400) == new Float2(20, 10), "new perspective camera default height");
    follow.Follow = actor;
    scene.Add(root);

    var mapObject = new GameObject("Bounds");
    var grid = mapObject.AddComponent<Grid>();
    var map = mapObject.AddComponent<Tilemap>();
    map.SetCell(-25, -15, 1);
    map.SetCell(24, 14, 1);
    scene.Add(mapObject);
    follow.BoundsSource = mapObject;

    long coldStart = GC.GetAllocatedBytesForCurrentThread();
    long begin = Stopwatch.GetTimestamp();
    follow.UpdateCamera(0, 800, 400);
    long elapsed = Stopwatch.GetTimestamp() - begin;
    long cold = GC.GetAllocatedBytesForCurrentThread() - coldStart;
    Console.WriteLine($"First follow including initial cell bounds: {cold} B, {elapsed * 1e6 / Stopwatch.Frequency:F1} us");
    Check(camera.IsOrthographic && follow.ViewSize == new Float2(20, 10), "full vertical extent");
    follow.UseTopDownPreset();
    foreach (int x in new[] { -1, 1 })
    foreach (int y in new[] { -1, 1 })
    {
        actor.Transform.Position = new(99*x, 99*y, 30);
        follow.UpdateCamera(0, 800, 400, true);
        Near(root.Transform.Position, 15*x, 10*y, "four corners");
    }
    follow.UpdateCamera(0, 1000, 400);
    Near(root.Transform.Position, 12.5f, 10, "resize");
    mapObject.Transform.Position = new(-3, 4, 0);
    follow.UpdateCamera(0, 1000, 400, true);
    Near(root.Transform.Position, 9.5f, 14, "moving layer");
    grid.CellSize = new(2, 1, 0);
    follow.UpdateCamera(0, 1000, 400, true);
    Near(root.Transform.Position, 34.5f, 14, "resized cells");
    grid.Layout = GridLayout.Isometric;
    map.ClearAllTiles();
    map.SetCell(0, 0, 1);
    Check(map.TryGetWorldBounds(out var min, out var max) && min == new Float2(-4, 4) &&
          max == new Float2(-2, 5), "isometric footprint");
    follow.UpdateCamera(0, 800, 400);
    Near(root.Transform.Position, -3, 4.5f, "undersized room");
    map.ClearAllTiles();
    Check(!follow.TryGetLimits(out _, out _), "empty map");
    follow.UseLimits = true;
    follow.LimitMin = new(10, 10);
    follow.LimitMax = new(-10, -10);
    follow.UpdateCamera(0, 800, 400, true);
    Near(root.Transform.Position, 0, 5, "reversed manual fallback");
    camera.Viewrect = new(0, 0, .5f, 1);
    follow.UpdateCamera(0, 800, 400, true);
    Near(root.Transform.Position, 5, 5, "split screen");
    camera.Viewrect = new(0, 0, 1, 1);
    camera.Aspect = 1;
    Check(follow.GetViewSize(800, 400) == new Float2(10, 10), "custom aspect");
    camera.ResetAspect();
    follow.UseLimits = false;

    var pixel = root.AddComponent<PixelPerfectCamera>();
    pixel.AssetsPPU = 20;
    pixel.RefResolutionX = 320;
    pixel.RefResolutionY = 180;
    pixel.CropFrame = true;
    follow.UsePlatformerPreset();
    actor.Transform.Position = default;
    follow.UpdateCamera(0, 911, 480, true);
    pixel.Apply(camera, 911, 480);
    Check(follow.ViewSize == new Float2(16, 9) && pixel.Zoom == 2, "cropped lens");
    actor.Transform.Position = new(0, .9f, 0);
    follow.UpdateCamera(.25f, 911, 480);
    Near(root.Transform.Position, 0, .5f, "jump inside vertical zone");

    follow.UseTopDownPreset();
    follow.DeadZone = default;
    follow.UseLimits = true;
    follow.LimitMin = new(-12.017f, -.307f);
    follow.LimitMax = new(12.017f, 1.000f);
    actor.Transform.Position = new(28, 6, 0);
    follow.UpdateCamera(0, 911, 480, true);
    pixel.Apply(camera, 911, 480);
    Near(root.Transform.Position, 4, .3465f, "snap stays inside, short axis centered");
    actor.Transform.Position = new(-36, 0, 0);
    follow.ResetSmoothing();
    Near(root.Transform.Position, -4, .3465f, "teleport");
    follow.UseLimits = false;
    pixel.Upscale = true;
    actor.Transform.Position = new(1.026f, 0, 0);
    follow.UpdateCamera(0, 911, 480, true);
    Near(root.Transform.Position, 1.05f, 0, "upscale reference pixels");
    pixel.Upscale = false;
    pixel.StretchFill = true;
    follow.UpdateCamera(0, 911, 480, true);
    Near(root.Transform.Position, 1.026f, 0, "stretch disables snap");
    pixel.StretchFill = false;

    foreach (int fps in new[] { 30, 60, 120 })
    {
        actor.Transform.Position = default;
        follow.UpdateCamera(0, 911, 480, true);
        actor.Transform.Position = new(3, 0, 0);
        for (int i = 0; i < fps; i++) follow.UpdateCamera(1f / fps, 911, 480);
        float expected = 3 * (1 - MathF.Exp(-1f / follow.Damping.X));
        Check(MathF.Abs(follow.SmoothedPosition.X - expected) < .00001f, "frame rate independent damping");
        actor.Transform.Position = default;
        follow.UpdateCamera(0, 911, 480, true);
        float last = 0, worst = 0;
        int steps = 0;
        for (int i = 1; i <= fps * 6; i++)
        {
            actor.Transform.Position = new(i * .1f / fps, 0, 0);
            follow.UpdateCamera(1f / fps, 911, 480);
            pixel.Apply(camera, 911, 480);
            float x = root.Transform.Position.X;
            Check(x >= last && x - last <= .02501f, "no backwards motion or double step");
            if (x != last) steps++;
            worst = MathF.Max(worst, MathF.Abs(actor.Transform.Position.X - x));
            last = x;
        }
        Check(steps >= 23 && worst < .026f, "subpixel motion not lost");
        // Move at 60 Hz, with zero or multiple physics steps between rendered frames.
        follow.UseLimits = true;
        follow.LimitMin = new(-12.017f, -8);
        follow.LimitMax = new(12.017f, 8);
        actor.Transform.Position = new(3.9f, 0, 0);
        follow.UpdateCamera(0, 911, 480, true);
        last = root.Transform.Position.X;
        for (int i = 0; i < 3 * fps; i++)
        {
            int tick = (i + 1) * 60 / fps;
            actor.Transform.Position = new(3.9f + tick * .005f, 0, 0);
            follow.UpdateCamera(1f / fps, 911, 480);
            pixel.Apply(camera, 911, 480);
            float x = root.Transform.Position.X;
            Check(x >= last && x <= 4.017f, "fixed-step boundary jitter");
            last = x;
        }
        Check(MathF.Abs(last - 4) < 1e-5f, "identical final right edge");
        follow.UseLimits = false;
        Console.WriteLine($"{fps} FPS: {steps} steps, peak relative error {worst:F5} units, edge {last:F3}");
    }

    var layer = new GameObject("Far sky");
    var scroll = layer.AddComponent<Parallax2D>();
    scroll.Camera = root;
    scroll.ScrollScale = new(.5f, 0);
    scroll.RepeatSize = new(4, 0);
    scene.Add(layer);
    root.Transform.Position = new(0, 0, -11);
    layer.Transform.Position = new(0, 0, 3);
    scroll.ResetOrigin();
    foreach (float x in new[] { -17, -1, 13, 1, 0 })
    {
        root.Transform.Position = new(x, -1, -11);
        scroll.LateUpdate();
        Float3 p = layer.Transform.Position;
        float cycles = (p.X - x * .5f) / 4;
        Check(MathF.Abs(p.X - x) <= 2 && cycles == MathF.Round(cycles) && p.Y == -1 && p.Z == 3,
            "repeating panorama, both directions");
    }
    follow.Follow = layer;
    follow.UpdateCamera(.016f, 911, 480);
    Near(root.Transform.Position, 0, -1, "target switch");
    follow.Follow = actor;
    grid.Layout = GridLayout.Rectangle;
    grid.CellSize = new(1, 1, 0);
    for (int y = -32; y < 32; y++)
    for (int x = -32; x < 32; x++) map.SetCell(x, y, 1);

    using var output = new RenderTexture(911, 480, true, [TextureImageFormat.Color4bSrgb]);
    camera.Target = output;
    int frame = 0;
    void Step()
    {
        actor.Transform.Position = new(((frame++ & 2047) - 1024) * .03f, 0, 0);
        follow.LateUpdate();
        scroll.LateUpdate();
        PixelPerfectCamera.TryApply(camera);
        camera.UpdateRenderData();
    }
    for (int i = 0; i < 2048; i++) Step();
    for (int run = 0; run < 3; run++)
    {
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        begin = Stopwatch.GetTimestamp();
        for (int i = 0; i < 10000; i++) Step();
        elapsed = Stopwatch.GetTimestamp() - begin;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        int gen0 = GC.CollectionCount(0) - g0, gen1 = GC.CollectionCount(1) - g1;
        Console.WriteLine($"Follow + 4096 cells + pixel + parallax: {elapsed * 1e5 / Stopwatch.Frequency:F0} ns/op, " +
            $"{bytes} B / 10000 iterations, Gen0 {gen0}, Gen1 {gen1}");
        Check(bytes == 0, "stable camera allocations");
    }
    {
        follow.LateUpdate();
        PixelPerfectCamera.TryApply(camera);
        camera.UpdateRenderData();
        Check(camera.PixelRectX == 135 && camera.PixelRectY == 60 && camera.PixelRectWidth == 640 &&
            camera.PixelRectHeight == 360 && MathF.Abs(camera.Aspect - 16f/9) < .00001f, "actual crop destination");
        camera.Viewrect = new(0, 0, .5f, 1);
        follow.LateUpdate();
        PixelPerfectCamera.TryApply(camera);
        camera.UpdateRenderData();
        Check(camera.PixelRectX == 68 && camera.PixelRectY == 150 && camera.PixelRectWidth == 320 &&
            camera.PixelRectHeight == 180 && follow.ViewSize == new Float2(16, 9), "split-screen crop destination");
        camera.Target = null;
    }

    foreach (var level in new[] { Camera2DExamples.Level.Platformer, Camera2DExamples.Level.TopDown })
    {
        var go = new GameObject("Sample");
        var sample = go.AddComponent<Camera2DExamples>();
        scene.Add(go);
        sample.Example = level;
        sample.Start();
        var driver = go.GetComponent<CameraFollow2D>()!;
        Check(driver.UpdateCamera(0, 1280, 720), "sample follow");
        Check(driver.TryGetLimits(out var lower, out var upper) && upper.X > lower.X, "sample playable area");
        if (level == Camera2DExamples.Level.TopDown)
        {
            var agent = driver.Follow!.GetComponent<NavMeshAgent2D>()!;
            Check(agent.SetDestination(new(14.5f, 10.5f, 0)), "forest click");
            for (int i = 0; i < 300; i++)
            {
                agent.Update();
                driver.UpdateCamera(1f / 60, 1280, 720);
            }
            Check(!agent.HasPath && go.Transform.Position.X > 8, "navigate behind tree to far corner");
        }
    }
    Console.WriteLine("CameraProbe passed");
}
finally
{
    Scene.Unload();
    Time.TimeStack.Pop();
    Application.IsPlaying = false;
}

static void Near(Float3 actual, float x, float y, string message) =>
    Check(MathF.Abs(actual.X - x) < .0001f && MathF.Abs(actual.Y - y) < .0001f && actual.Z == -11,
        $"{message}, expected {x},{y},-11 got {actual}");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
