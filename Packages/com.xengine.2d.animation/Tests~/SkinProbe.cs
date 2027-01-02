// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView.Editors;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
}

static void Render()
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
    using var tex = new Texture2D(32, 16);
    var colors = new byte[32 * 16 * 4];
    for (int i = 0; i < colors.Length / 4; i++)
    {
        colors[i * 4 + (i % 32 < 16 ? 0 : 1)] = 255;
        colors[i * 4 + 3] = 255;
    }
    tex.SetData<byte>(colors);
    Sprite Half(int x)
    {
        var sprite = new Sprite { Rect = new(x, 0, 16, 16), Texture = tex, PixelsPerUnit = 8 };
        sprite.BuildQuadGeometry();
        return sprite;
    }
    using var red = Half(0);
    using var green = Half(16);
    using var library = new SpriteLibrary();
    library.Add("Body", "red", red);
    library.Add("Body", "green", green);
    var actor = new GameObject("Actor");
    var arm = new GameObject("Arm");
    arm.SetParent(actor, false);
    var renderer = actor.AddComponent<SpriteRenderer>();
    renderer.Material = SpriteRenderer.DefaultSpriteMaterial;
    var skin = actor.AddComponent<SpriteSkin>();
    skin.Bones = [arm.AddComponent<Bone2D>()];
    var costume = actor.AddComponent<SpriteResolver>();
    costume.Library = library;
    costume.Category = "Body";
    costume.Label = "red";
    Check(costume.Resolve() && skin.GenerateMesh(8, 8) && skin.BindAutomatic(), "bind actor");
    var animator = actor.AddComponent<Animator2D>();
    using var clip = new AnimationClip { Name = "Reach", Duration = 1 };
    clip.Bones.Add(new() { BoneName = "Arm", PosX = new XEngine.Runtime.AnimationCurve([new(0, 0), new(1, 4)]) });
    scene.Add(actor);
    scene.Enable();
    Check(animator.Play(clip), "select Reach");
    var pixels = new byte[128 * 128 * 4];
    (int r, int g) Pixel(int x)
    {
        int i = (128 * 64 + x) * 4;
        return (pixels[i], pixels[i+1]);
    }
    void Frame(string name, int uploads)
    {
        camera.UpdateRenderData();
        Graphics.BeginFrame();
        RenderStats.BeginFrame();
        try { camera.Render(); }
        finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
        target.MainTexture.GetData<byte>(pixels);
        var stats = RenderStats.Last;
        Console.WriteLine($"{name}: L={Pixel(32)} M={Pixel(64)} R={Pixel(96)} uploads={stats.SpriteSkinUploads}, vertices={stats.SpriteSkinVertices}, bytes={stats.MeshVertexUploadBytes}");
        Check(stats.SpriteSkinUploads == uploads && stats.SpriteSkinVertices == uploads * 81, name + " upload count");
    }
    Frame("bind", 1);
    Check(Pixel(64) is (> 180, < 25) && Pixel(96).r < 25, "red bind");
    Frame("cached", 0);
    animator.Advance(.5f);
    Frame("reach", 1);
    Check(RenderStats.Last.MeshVertexUploadBytes == 81 * 12, "only the position stream changed");
    Check(Pixel(64).r < 25 && Pixel(96) is (> 180, < 25), "pose displaced pixels");
    Check(MathF.Abs(renderer.WorldBounds.Max.X - 3) < .001f, "deformed bounds");
    costume.Label = "green";
    costume.LateUpdate();
    Frame("swap", 1);
    Check(Pixel(96) is (< 25, > 180), "green region, same pose");
    costume.Label = "missing";
    Check(!costume.Resolve() && ReferenceEquals(renderer.Sprite.ResWeak, green), "missing costume preserves previous sprite");
    renderer.FlipX = true;
    Frame("flip", 1);
    Check(Pixel(32).g > 180 && Pixel(96).g < 25, "mirrored pose");
    skin.Enabled = false;
    Frame("disabled", 0);
    Check(Pixel(64).g > 180 && Pixel(32).g < 25, "normal quad after disable");
    skin.Enabled = true;
    Frame("enabled", 1);
    Check(Pixel(32).g > 180 && Pixel(64).g < 25, "rebind after enable");
    renderer.FlipX = false;
    actor.Transform.LocalPosition = new(50, 0, 0);
    animator.SeekSeconds(.25f);
    Frame("offscreen pose", 0);
    actor.Transform.LocalPosition = Float3.Zero;
    Frame("return", 1);
    Check(Pixel(64).g > 180, "latest pose after cull");
    using var turn = new AnimationClip { Name = "Turn", Duration = 1 };
    var record = AnimationRecording.Instance;
    arm.Transform.LocalPosition = new(2, 0, 0);
    arm.Transform.LocalEulerAngles = new(0, 0, -20);
    Check(record.Begin(actor, turn), "record");
    try
    {
        arm.Transform.LocalEulerAngles = Float3.Zero;
        record.Tick(0);
        arm.Transform.LocalEulerAngles = new(0, 0, 90);
        record.Tick(1);
    }
    finally { record.End(); }
    Check(animator.Play(turn), "play recorded quaternion");
    animator.Advance(.5f);
    var direction = arm.Transform.Right;
    Check(MathF.Abs(direction.X - .7071f) < .01f && MathF.Abs(direction.Y - .7071f) < .01f,
        $"recording interpolated 45°: {direction}");
    Frame("recorded rotation", 1);
    Console.WriteLine("PASS Metal skinned sprite, pose cache, animation, bounds, UV swap, mirror, disable/enable");
}

static void Example(bool preview)
{
    using var scene = new Scene();
    using var target = new RenderTexture(256, 192, true, [TextureImageFormat.Color4bSrgb]);
    using var pipeline = new StandardRenderPipeline { RendererKind = RendererKind.Renderer2D };
    var eye = new GameObject("Camera");
    var camera = eye.AddComponent<Camera>();
    camera.Pipeline = pipeline;
    camera.Target = target;
    var sample = eye.AddComponent<RibbonFish2D>();
    scene.Add(eye);
    scene.Enable();
    scene.Update();
    var player = scene.FindObjectsOfType<Animator2D>()[0]!;
    var ik = scene.FindObjectsOfType<BoneIK2D>()[0]!;
    Check(player.IsPlaying && player.Animation == "Swim", "sample autoplay");
    player.Pause();
    player.SeekSeconds(0);
    var pixels = new byte[256 * 192 * 4];
    var strip = preview ? new byte[1024 * 144 * 4] : null;
    int column = 0;
    (int green, int red, int hash) Read(string state)
    {
        camera.UpdateRenderData();
        Graphics.BeginFrame();
        RenderStats.BeginFrame();
        try { camera.Render(); }
        finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
        target.MainTexture.GetData<byte>(pixels);
        if (strip != null)
        {
            for (int y = 0; y < 144; ++y)
                pixels.AsSpan((y + 24) * 256 * 4, 256 * 4).CopyTo(strip.AsSpan((y * 1024 + column * 256) * 4));
            column++;
        }
        int green = 0, red = 0, hash = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i+1] > pixels[i] + 80) green++;
            if (pixels[i] > pixels[i+1] + 80) red++;
            hash = unchecked(hash * 31 + pixels[i+1]);
        }
        Console.WriteLine($"RibbonFish {state}: lagoon={green}, ember={red}, vertices={RenderStats.Last.SpriteSkinVertices}");
        Check(RenderStats.Last.SpriteSkinVertices == 407, state + " sample pose");
        return (green, red, hash);
    }
    var rest = Read("rest");
    player.SeekSeconds(.4f);
    var bent = Read("bend");
    Check(rest.green > 200 && bent.green > 200 && bent.hash != rest.hash, "sample bends");
    sample.Swap();
    scene.Update();
    var ember = Read("swap");
    Check(ember.red > 200 && ember.green == 0, "sample swaps");
    ik.Solve(new(2.4f, .8f));
    var solved = Read("IK");
    Check(solved.red > 200 && solved.hash != ember.hash, "sample IK");
    if (strip != null) XEngine.Runtime.Capture.PngEncoder.Write("poses.png", strip, 1024, 144);
}

static void Authoring()
{
    var scene = new Scene();
    Scene.Load(scene);
    try
    {
        var actor = new GameObject("Actor");
        var skin = actor.AddComponent<SpriteSkin>();
        var id = skin.Identifier;
        scene.Add(actor);
        var tool = new SpriteSkinSceneEditor(skin);
        tool.CreateBone(actor, new(-1, 0, 0), Float3.Zero);
        Undo.FlushUndoRecordObjects();
        tool.CreateBone(skin.Bones[0].GameObject, Float3.Zero, new(1, 0, 0));
        Undo.FlushUndoRecordObjects();
        Check(skin.Bones.Length == 2, "draw child");
        Undo.PerformUndo();
        Check(Undo.FindComponent(id) is SpriteSkin { Bones.Length: 1 }, "undo child");
        Undo.PerformRedo();
        skin = (SpriteSkin)Undo.FindComponent(id)!;
        Check(skin.Bones.Length == 2 && skin.Bones[1].Transform.Parent == skin.Bones[0].Transform, "redo child");
        using var sprite = new Sprite { Rect = new(0, 0, 200, 100) };
        skin.GetComponent<SpriteRenderer>()!.Sprite = sprite;
        Check(skin.GenerateMesh(4, 2) && skin.BindAutomatic(), "authoring bind");
        float before = skin.GetWeight(0, 0);
        var stroke = new Undo.ComponentDrag(skin, "Paint Sprite Weights");
        skin.SetWeight(0, 0, .5f);
        skin.SetWeight(0, 0, .125f);
        stroke.Complete(false);
        Undo.PerformUndo();
        Check(skin.GetWeight(0, 0) == before, "undo stroke");
        Undo.PerformRedo();
        Check(skin.GetWeight(0, 0) == .125f, "redo stroke");
        var cancel = new Undo.ComponentDrag(skin, "Paint Sprite Weights");
        skin.SetWeight(0, 0, 1);
        cancel.Complete(true);
        Check(skin.GetWeight(0, 0) == .125f && !skin.Bones[1].IsDisposed, "cancel brush");
        Console.WriteLine("PASS draw hierarchy, undo/redo, grouped weight stroke, cancel");
    }
    finally { Undo.Clear(); Scene.Unload(); }
}

Application.IsPlaying = false;
Authoring();
Application.IsPlaying = true;
GraphicsBackendSelection.Preferred = GraphicsBackend.Metal;
Graphics.Initialize(debug: false);
try { Render(); Example(Array.IndexOf(args, "--preview") >= 0); }
finally { Graphics.FlushDeferredDisposes(); Graphics.Dispose(); }
