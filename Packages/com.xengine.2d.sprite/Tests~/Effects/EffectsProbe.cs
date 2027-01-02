// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Profiles;
using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.ParticleSystem.Modules;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

static void Simulation()
{
    using var scene = new Scene();
    var root = new GameObject("Root");
    var bone = new GameObject("Blade");
    bone.SetParent(root, false);
    var ps = root.AddComponent<ParticleSystemComponent>();
    ps.EmissionBone = bone.AddComponent<Bone2D>();
    ps.BoneOffset = new(1, 0);
    ps.SimulationSpace = SimulationSpace.World;
    ps.Emission.ShapeEnabled = false;
    ps.Initial.StartSpeed = new(10);
    ps.Collision.Enabled = true;
    ps.Collision.Mode = CollisionMode.World2D;
    ps.Collision.Dampen = .2f;
    ps.Collision.Bounce = .5f;
    ps.Collision.ParticleRadius = .1f;
    ps.RandomSeed = 123;
    var child = new GameObject("Hits");
    child.SetParent(root, false);
    var hits = child.AddComponent<ParticleSystemComponent>();
    hits.PlayOnEnable = false;
    hits.SimulationSpace = SimulationSpace.World;
    ps.SubEmitters.Enabled = true;
    ps.SubEmitters.Emitters.Add(new() { Trigger = SubEmitterTrigger.Collision, TargetPath = "Hits" });
    scene.Add(root);
    foreach (float y in new[] { 1f, 2f })
    {
        var block = new GameObject("Block");
        block.Transform.Position = new(0, y, 0);
        var collider = block.AddComponent<BoxCollider2D>();
        collider.Size = new(12, .2f);
        collider.IsTrigger = y == 1;
        scene.Add(block);
    }
    scene.Enable();
    ps.Play();
    ps.Emit(1);
    ps.Simulate(.1f);
    Check(ps.Collision.CollidedSeeds.Count == 0 && ps.Particles[0].Position == new Float3(1, 1, 0),
        "no speculative sweep, ignore sensor");
    ps.Simulate(.3f);
    Particle p = ps.Particles[0];
    Console.WriteLine($"center {p.Position} velocity {p.Velocity} hits {hits.ParticleCount}");
    Check(ps.Collision.CollidedSeeds.Count == 1 && p.Position.Y is > 1.77f and < 1.82f &&
        MathF.Abs(p.Velocity.Y + 4) < .001f && hits.ParticleCount == 1, "circle sweep, bounce and collision sub-emitter");
    ps.Clear();
    ps.Collision.Triggers2D = QueryTriggerInteraction.Collide;
    ps.Collision.ParticleRadius = 0;
    ps.Collision.LifetimeLoss = 1;
    ps.Emit(1);
    ps.Simulate(.5f);
    Check(ps.ParticleCount == 0 && hits.ParticleCount == 2 && hits.Particles[1].Position.Y is > .87f and < .91f,
        "ray sensor hit, immediate retirement");
    ps.Collision.LifetimeLoss = 0;
    ps.Collision.CollidesWith = LayerMask.Nothing;
    ps.Emit(1);
    ps.Simulate(.5f);
    Check(ps.Collision.CollidedSeeds.Count == 0 && ps.Particles[0].Position.Y > 4, "layer filter and seed reset");
    ps.Stop();
    ps.Collision.CollidesWith = LayerMask.Everything;
    ps.SimulationSpace = SimulationSpace.Local;
    root.Transform.LocalScale = new(2, 3, 1);
    ps.Play();
    ps.Emit(1);
    ps.Simulate(.2f);
    Check(MathF.Abs(ps.Particles[0].Position.Y - .3f) < .01f && ps.Particles[0].Velocity.Y < 0, "local scale");
    ps.Stop();
    ps.SimulationSpace = SimulationSpace.World;
    root.Transform.LocalScale = Float3.One;
    ps.Collision.Enabled = false;
    ps.Initial.StartSpeed = new(0);
    ps.Emission.RateOverDistance = new(2);
    ps.Play();
    bone.Transform.LocalPosition = new(2, 0, 0);
    ps.Simulate(.1f);
    Check(ps.ParticleCount == 4 && ps.Particles[0].Position.X == 1.5f && ps.Particles[3].Position.X == 3,
        "socket distance interpolation");
    bone.Transform.LocalEulerAngles = new(0, 0, 90);
    ps.Emit(1);
    Check(Float3.Distance(ps.Particles[4].Position, new(2, 1, 0)) < .001f && ps.Particles[0].Position.X == 1.5f,
        "rotated socket, independent sparks");

    ps.InheritVelocity.Enabled = true;
    ps.InheritVelocity.Curve = new(1);
    bone.Transform.LocalPosition += Float3.UnitX;
    ps.Simulate(.5f);
    Check(Float3.Distance(ps.Particles[^1].Velocity, new(0, 2, 0)) < .001f, "socket motion inherited in world space");
    bone.Transform.LocalPosition -= Float3.UnitX;
    ps.InheritVelocity.Enabled = false;

    ps.Stop();
    hits.Clear();
    ps.Emission.RateOverDistance = new(0);
    ps.Initial.StartSpeed = new(10);
    ps.Collision.Enabled = true;
    ps.Collision.Triggers2D = QueryTriggerInteraction.Ignore;
    ps.Collision.ParticleRadius = .1f;
    bone.Transform.LocalPosition = Float3.Zero;
    bone.Transform.LocalEulerAngles = Float3.Zero;
    ps.Duration = .2f;
    ps.Play();
    ps.Emit(1);
    ps.Simulate(.25f);
    Check(ps.Particles[0].Velocity.Y < 0 && hits.ParticleCount == 1 &&
        ps.Collision.CollidedSeeds.Count == 1 && ps.Collision.CastCount2D == 2, "whole call collision counters");
    ps.Stop();
    ps.Duration = 5;
    ps.Collision.MaxImpacts2D = 3;
    ps.Play();
    ps.Emit(1);
    ps.Simulate(.25f);
    Check(ps.Particles[0].Position.Y is > 1.48f and < 1.56f, "remaining bounce travel");
    ps.Stop();
    ps.SimulationSpace = SimulationSpace.Local;
    ps.Initial.StartSpeed = new(0);
    ps.Play();
    ps.Emit(1);
    ps.Simulate(1f / 60);
    root.Transform.Position = new(0, 3, 0);
    ps.Simulate(1f / 60);
    Check(root.Transform.TransformPoint(ps.Particles[0].Position).Y < 1.81f &&
        ps.Collision.CollidedSeeds.Count == 1, "sweep parent translation");
    ps.Stop();
    ps.Collision.Enabled = false;
    ps.SimulationSpace = SimulationSpace.World;
    root.Transform.Position = Float3.Zero;
    ps.Emission.RateOverDistance = new(2);
    ps.InheritVelocity.Enabled = true;
    ps.Play();
    ps.Pause();
    bone.Transform.LocalPosition = new(10, 0, 0);
    ps.Resume();
    ps.Simulate(1f / 60);
    Check(ps.ParticleCount == 0 && ps.InheritVelocity.EmitterVelocity == Float3.Zero, "pause rebases socket");
    ps.TeleportDistance = 3;
    bone.Transform.LocalPosition = new(2,0,0);
    ps.Simulate(.01f);
    ps.TeleportDistance = 0;
    ps.EmissionBone = null;
    ps.Simulate(.01f);
    Check(ps.ParticleCount == 0 && ps.InheritVelocity.EmitterVelocity == Float3.Zero, "teleport and socket replacement");
    ps.EmissionBone = bone.GetComponent<Bone2D>();
    ps.Stop();
    ps.InheritVelocity.Enabled = false;
    bone.Transform.LocalEulerAngles = new(0,0,90);
    var ribbon = bone.AddComponent<EffectRibbon2D>();
    ribbon.Mode = RibbonMode2D.Slash;
    ribbon.Step(0);
    bone.Transform.LocalEulerAngles = Float3.Zero;
    ribbon.Step(.02f);
    var strip = ribbon.BuildStrip();
    Check(strip.Length == 4 && strip[1].X == 3 && strip[3].Y > .99f, "blade endpoints");
    ribbon.Emitting = false;
    ribbon.Step(1);
    Check(ribbon.PointCount == 0, "expire blade");
    ribbon.Emitting = true;
    ribbon.MaxSegmentLength = .15f;
    ribbon.Step(0);
    bone.Transform.LocalEulerAngles = new(0,0,90);
    ribbon.Step(.02f);
    var arc = ribbon.BuildStrip();
    Check(arc.Length > 10 && MathF.Abs(Float3.Distance(arc[4], arc[5]) - 1) < .001f, "arc subdivision retains length");
    ps.Clock = ribbon.Clock = root.AddComponent<ActionClock2D>();
    ps.Clock.Freeze(.5f);
    ribbon.Step(1);
    Check(ribbon.PointCount > 4, "shared stop holds ribbon");
    ps.Clock.Resume();
    ribbon.TeleportDistance = 2;
    bone.Transform.LocalPosition += new Float3(4,0,0);
    ribbon.Step(.01f);
    Check(ribbon.PointCount == 1, "teleport breaks strip");
    ribbon.MaxSegmentLength = 0;
    ribbon.Mode = RibbonMode2D.Trail;
    ribbon.Samples = 4;
    for (int i = 0; i < 10; i++) { bone.Transform.LocalPosition = new(i, 0, 0); ribbon.Step(.01f); }
    Check(ribbon.PointCount == 4 && ribbon.BuildStrip()[6].X == 6, "bounded trail history");
    ribbon.Mode = RibbonMode2D.Lightning;
    ribbon.Step(.1f);
    var original = ribbon.BuildStrip().ToArray();
    ribbon.Clear();
    ribbon.Step(.1f);
    Check(ribbon.BuildStrip().SequenceEqual(original), "repeatable bolt");
    ribbon.Mode = RibbonMode2D.Path;
    ribbon.Points = [new(0, 0), new(0, 0), new(1, 1)];
    ribbon.Step(0);
    Check(ribbon.BuildStrip().Length == 6 && float.IsFinite(ribbon.BuildStrip()[0].Y), "degenerate path");
    ps.Stop();
    ps.Emission.RateOverTime = new(120);
    Application.IsPlaying = false;
    try
    {
        ps.StepPreview();
        ps.StepPreview();
        Check(!ps.IsPlaying && ps.ParticleCount == 4, "paused single-step preview");
        ps.Stop();
        ps.Emission.RateOverTime = new(0);
        ps.Emission.RateOverDistance = new(2);
        ps.StepPreview();
        bone.Transform.LocalPosition += Float3.UnitX;
        ps.StepPreview();
        Check(ps.ParticleCount == 2, "consecutive preview steps preserve socket motion");
        ps.Resume();
        ps.Clock.Freeze(.1f);
        bone.Transform.LocalPosition += Float3.UnitX;
        ps.Simulate(.01f);
        ps.Clock.Resume();
        ps.Simulate(.01f);
        Check(ps.ParticleCount == 2 && ps.InheritVelocity.EmitterVelocity == Float3.Zero, "hit stop rebases socket on wake");
        ps.Stop();
        ps.Emission.RateOverTime = new(120);
        ps.StartDelay = .025f;
        ps.StepPreview();
        ps.StepPreview();
        ps.Resume();
        ps.Simulate(1f / 60);
        Check(ps.IsPlaying && ps.ParticleCount >= 2, "step and resume preserve start delay");
    }
    finally { Application.IsPlaying = true; }
}

static void Preview()
{
    Application.IsPlaying = false;
    using var scene = new Scene();
    using var clip = new AnimationClip { Name = "Preview", Duration = 1 };
    clip.Bones.Add(new()
    {
        BoneName = "Blade", PosX = new([new(0,0), new(1,6)]),
        PosY = new([new(0,0)]), PosZ = new([new(0,0)])
    });
    var actor = new GameObject("Actor");
    var bone = new GameObject("Blade");
    bone.SetParent(actor, false);
    bone.Transform.LocalPosition = new(-3,0,0);
    actor.AddComponent<Animator2D>().Clips = [clip];
    var ps = actor.AddComponent<ParticleSystemComponent>();
    ps.EmissionBone = bone.AddComponent<Bone2D>();
    ps.Emission.RateOverTime = new(120);
    ps.RandomSeed = 12345;
    var fx = bone.AddComponent<EffectRibbon2D>();
    fx.Mode = RibbonMode2D.Trail;
    fx.Spacing = .001f;
    scene.Add(actor);
    var panel = new XEngine.Editor.GUI.Panels.EffectsPreview2DWindow();
    try
    {
        panel.Bind(actor);
        panel.Seek(12);
        panel.AdvancePreview();
        Check(ps.ParticleCount == 24 && bone.Transform.LocalPosition.X > 0 &&
            fx.PointCount > 1 && ps.PreviewControlled && fx.PreviewControlled, "linked clip, emission and trail preview");
        var p = ps.Particles[0].Position;
        panel.Seek(4);
        panel.AdvancePreview();
        Check(ps.ParticleCount == 8, "preview reverse rebuilds history");
        panel.Seek(12);
        panel.AdvancePreview();
        Check(ps.ParticleCount == 24 && ps.Particles[0].Position == p, "seeded preview replay");
    }
    finally { panel.OnClosed(); Application.IsPlaying = true; }
    Check(!ps.PreviewControlled && !fx.PreviewControlled && ps.ParticleCount == 0 && fx.PointCount == 0 &&
        bone.Transform.LocalPosition == new Float3(-3,0,0), "preview exit restores original pose and releases control");
}

static void Atlas()
{
    Guid main = Guid.NewGuid(), normal = Guid.NewGuid(), page = Guid.NewGuid(), aux = Guid.NewGuid();
    using var sprite = new Sprite { AssetID = Guid.NewGuid(), Texture = new AssetRef<Texture2D>(main),
        Rect = new(1, 1, 3, 3), PixelsPerUnit = 1 };
    sprite.SecondaryTextures["_NormalMap"] = new AssetRef<Texture2D>(normal);
    var region = new SpriteAtlasRegion { SpriteId = sprite.AssetID, Rect = new(1, 1, 2, 2),
        SourceRect = sprite.Rect, SourcePivot = sprite.Pivot, SourceTexture = main, TrimOffset = new(1, 1),
        SecondarySources = new() { ["_NormalMap"] = normal } };
    var input = new byte[4 * 4 * 4];
    for (int i = 0; i < 16; i++) input[4 * i] = (byte)i;

    var index = new SpriteAtlasCatalog { Pages = [new() { Width = 4, Height = 4, Texture = page,
        SecondaryPages = new() { ["_NormalMap"] = aux }, Regions = [region] }] };
    using var texture = Texture2D.FromRgbaPixels(input, 4, 4, srgbSampling: false);
    texture.Srgb = false;
    string cache = Path.GetTempPath();
    var file = new FileInfo(Path.Combine(cache, $"{normal}.asset"));
    var outputs = new Dictionary<string, Texture2D>();
    try
    {
        Serializer.Serialize(texture).WriteToBinary(file);
        var sizes = new Dictionary<Guid, Int2> { [main] = new(4,4) };
        SpriteAtlasImporter.Inputs.BakeMaps(index.Pages[0], 1, outputs, cache, sizes);
        var map = outputs["_NormalMap"];
        var bytes = Serializer.Serialize(map)["Data"].ByteArrayValue;
        Check(!map.Srgb && bytes[0] == 10 && bytes[60] == 15 && bytes[12] == 11, "cached atlas trim and extrude");
        sizes[main] = new(4, 5);
        bool rejected = false;
        try { SpriteAtlasImporter.Inputs.BakeMaps(index.Pages[0], 1, outputs, cache, sizes); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "reject mismatched secondary sheet");
    }
    finally
    {
        file.Delete();
        foreach (var map in outputs.Values) map.Dispose();
    }
    var collection = new AssetCollector.CollectionResult
    {
        AllAssets = [main, page, sprite.AssetID],
        RetentionReasons = new() { [page] = new("resources", page, []) }
    };
    Check(BuildSpriteAtlasPayloads.Select(index.Pages, collection, true).Length == 0, "incomplete bundle fallback");
    Check(BuildSpriteAtlasPayloads.Select(index.Pages, collection, false).Length == 1 && collection.AllAssets.Contains(aux)
        && collection.RetentionReasons[aux].Chain[^1].From == page, "build includes aligned page");
    SpriteAtlas.LoadCatalog(Serializer.Serialize(typeof(SpriteAtlasCatalog), index, TypeMode.None));
    try
    {
        var view = SpriteAtlas.GetRenderSprite(sprite, true)!;
        Check(view.Texture.AssetID == page && view.SecondaryTextures["_NormalMap"].AssetID == aux &&
            SpriteAtlas.ResolvePrefetch(sprite.AssetID, normal) == aux, "catalog round trip and prefetch");
        Check(ReferenceEquals(SpriteAtlas.GetRenderSprite(sprite), sprite), "preserve fixed-size particle canvas");
        sprite.SecondaryTextures.Clear();
        Check(ReferenceEquals(SpriteAtlas.GetRenderSprite(sprite, true), sprite), "stale atlas fallback");
    }
    finally { SpriteAtlas.SetPages([]); }
}

static void Pixels()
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
    static Texture2D Solid(byte r, byte g, byte b) =>
        Texture2D.FromRgbaPixels([r,g,b,255], 1, 1, srgbSampling: false);
    using var white = Solid(255, 255, 255);
    using var normal = Solid(235, 128, 196);
    using var emission = Solid(0, 255, 0);
    using var mask = Solid(255, 0, 255);
    using var sprite = new Sprite { Texture = white, Rect = new(0, 0, 1, 1), PixelsPerUnit = .5f };
    sprite.BuildQuadGeometry();
    var actor = new GameObject("Actor");
    var sr = actor.AddComponent<SpriteRenderer>();
    sr.Sprite = sprite;
    scene.Add(actor);
    var lamp = new GameObject("Red");
    var light = lamp.AddComponent<Light2D>();
    light.Color = Color.Red;
    light.InnerRadius = 4;
    light.OuterRadius = 5;
    lamp.Transform.Position = new(2, 0, 0);
    scene.Add(lamp);
    scene.Enable();
    var pixels = new byte[128 * 128 * 4];
    (int r, int g) Frame(string label)
    {
        camera.UpdateRenderData();
        Graphics.BeginFrame();
        RenderStats.BeginFrame();
        try { camera.Render(); }
        finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
        target.MainTexture.GetData<byte>(pixels);
        const int i = (64 * 128 + 64) * 4;
        Console.WriteLine($"{label} {pixels[i]},{pixels[i+1]},{pixels[i+2]} groups={RenderStats.Last.NormalLightGroups2D}");
        return (pixels[i], pixels[i + 1]);
    }
    Check(Frame("flat").r > 180 && RenderStats.Last.NormalLightGroups2D == 0, "flat base");
    sprite.SecondaryTextures["_NormalMap"] = normal;
    Check(Frame("facing").r > 180 && RenderStats.Last.NormalLightGroups2D == 1, "normal toward lamp");
    var other = new GameObject("Opposite");
    var second = other.AddComponent<Light2D>();
    second.Color = Color.Red;
    second.InnerRadius = 4;
    second.OuterRadius = 5;
    other.Transform.Position = new(-2,0,0);
    scene.Add(other);
    light.Intensity = second.Intensity = .35f;
    second.Enabled = false;
    int front = Frame("front only").r;
    second.Enabled = true;
    Check(Frame("opposite").r >= front - 1, "second light cannot darken");
    second.Enabled = false;
    light.Intensity = 1;
    light.LightType = Light2DType.Global;
    Check(Frame("ambient").r >= 253, "global light direction independent");
    light.LightType = Light2DType.Point;
    sr.FlipX = true;
    Check(Frame("flip").r < 40, "flipped tangent");
    lamp.Transform.Position = new(-2, 0, 0);
    Check(Frame("left").r > 180, "moving light");
    sr.FlipX = false;
    actor.Transform.LocalEulerAngles = new(0, 0, 90);
    lamp.Transform.Position = new(0, 2, 0);
    Check(Frame("up").r > 180, "rotated tangent and positive Y");
    lamp.Transform.Position = new(0, -2, 0);
    Check(Frame("down").r < 40, "negative Y");
    actor.Transform.LocalEulerAngles = Float3.Zero;
    lamp.Transform.Position = new(-2, 0, 0);
    sr.Size = new(2, 2);
    sprite.SecondaryTextures["_EmissionMap"] = emission;
    Check(Frame("emission") is (< 40, > 180), "unlit emission");
    sprite.SecondaryTextures["_MaskMap"] = mask;
    Check(Frame("mask").g < 20, "emission mask");
    using var noNormals = Solid(255,0,0);
    using var noLight = Solid(0,0,0);
    using var transparent = Texture2D.FromRgbaPixels([255,255,0,0], 1, 1, srgbSampling:false);
    sprite.SecondaryTextures["_MaskMap"] = noNormals;
    Check(Frame("mask blue").r > 200, "normal mask");
    sprite.SecondaryTextures["_MaskMap"] = noLight;
    Check(Frame("mask red").r < 20, "light mask");
    sprite.SecondaryTextures["_MaskMap"] = transparent;
    Check(Frame("mask alpha") is (<20, <20), "alpha mask");
    sprite.SecondaryTextures.Clear();
    Check(Frame("flat again") is (> 180, < 20) && RenderStats.Last.NormalLightGroups2D == 0, "release directional attachments");
    sr.Enabled = false;
    using var atlas = Texture2D.FromRgbaPixels([255,0,0,255, 0,255,0,255], 2, 1, srgbSampling: false);
    using var red = new Sprite { Texture = atlas, Rect = new(0, 0, 1, 1) };
    using var green = new Sprite { Texture = atlas, Rect = new(1, 0, 1, 1) };
    var ps = actor.AddComponent<ParticleSystemComponent>();
    ps.UV.Enabled = true;
    ps.UV.Mode = UVAnimationMode.Sprites;
    ps.UV.Sprites = [red, green, sprite];
    ps.UV.FramesPerSecond = 4;
    ps.UV.Loop = false;
    ps.Initial.StartSpeed = new(0);
    ps.Play();
    ps.Emit(1);
    Check(Frame("red frame") is (> 150, < 80), "sprite particle first frame");
    ps.Simulate(.26f);
    Check(Frame("green frame") is (< 80, > 150), "non-square UV scale");
    ps.Emit(1);
    Frame("same page");
    Check(RenderStats.Last.SpriteParticles == 2 && RenderStats.Last.SpriteParticleBatches == 1, "shared page");
    ps.Simulate(.26f);
    Frame("two pages");
    Check(RenderStats.Last.SpriteParticleBatches == 2, "split pages");
    ps.Clear();
    ps.UV.Sprites = [default];
    ps.Emit(1);
    Check(Frame("empty") is (< 20, < 20) && RenderStats.Last.SpriteParticles == 0, "skip unavailable frames");
    ps.Clear();
    using var clip = new AnimationClip { Duration = .6f };
    clip.SpriteTracks.Add(new() { Keys = [new(0, red), new(.1f, green)] });
    ps.UV.SpriteClip = clip;
    ps.UV.Loop = true;
    ps.Emit(1);
    ps.Simulate(.45f);
    Check(Frame("clip green").g > 150, "uneven exposure");
    ps.Simulate(.2f);
    Check(Frame("clip red").r > 150, "wrap clip");
    ps.Clear();
    ps.MaxParticles = 1024;
    ps.Emit(1024);
    Frame("1024");
    Check(RenderStats.Last.SpriteParticles == 1024 && RenderStats.Last.SpriteParticleBatches == 2, "1024 page limit");
    ps.Clear();
    var fx = actor.AddComponent<EffectRibbon2D>();
    fx.Mode = RibbonMode2D.Path;
    fx.Width = new(.5f, .5f);
    fx.Points = [new(-1, 0), new(1, 0)];
    fx.EndColor = Color.White;
    fx.Step(0);
    Check(Frame("path") is (> 150, > 150) && RenderStats.Last.EffectVertices2D == 4, "ribbon pixels");
}

static void RoundTrip()
{
    var scene = new Scene();
    Scene.Load(scene);
    try
    {
        var root = new GameObject("Emitter");
        var tip = new GameObject("Socket");
        tip.SetParent(root, false);
        var ps = root.AddComponent<ParticleSystemComponent>();
        var ribbon = root.AddComponent<EffectRibbon2D>();
        ribbon.Mode = RibbonMode2D.Slash;
        ribbon.EndSocket = tip;
        ps.EmissionBone = tip.AddComponent<Bone2D>();
        ps.Collision.Mode = CollisionMode.World2D;
        ps.UV.Mode = UVAnimationMode.Sprites;
        var frame = Guid.NewGuid();
        ps.UV.Sprites = [new AssetRef<Sprite>(frame)];
        scene.Add(root);
        Guid emitterId = ps.Identifier, boneId = ps.EmissionBone.Identifier;
        var snapshot = Serializer.Serialize(scene);
        Scene.Unload();
        var restored = Serializer.Deserialize<Scene>(snapshot)!;
        Scene.Load(restored);
        var loaded = restored.FindObjectByIdentifier<ParticleSystemComponent>(emitterId)!;
        var bone = restored.FindObjectByIdentifier<Bone2D>(boneId)!;
        Check(ReferenceEquals(loaded.EmissionBone, bone) &&
            ReferenceEquals(loaded.GetComponent<EffectRibbon2D>()!.EndSocket, bone.GameObject) &&
            loaded.UV.Mode == UVAnimationMode.Sprites && loaded.UV.Sprites[0].AssetID == frame &&
            loaded.Collision.Mode == CollisionMode.World2D, "scene reload preserves sockets and frames");
    }
    finally { Scene.Unload(); }
}

static void Battle(int fps)
{
    Time.TimeStack.Push(new TimeData { DeltaTime = 1f / fps, UnscaledDeltaTime = 1f / fps });
    try
    {
    const int width = 800, height = 600;
    using var target = new RenderTexture(width, height, true, [TextureImageFormat.Color4bSrgb]);
    using var pipeline = new StandardRenderPipeline { RendererKind = RendererKind.Renderer2D };
    using var scene = new Scene();
    var eye = new GameObject("Camera");
    var camera = eye.AddComponent<Camera>();
    camera.Pipeline = pipeline;
    camera.Target = target;
    eye.AddComponent<BattleEffects2D>();
    scene.Add(eye);
    scene.Enable();
    scene.Update();
    var sparks = scene.FindObjectsOfType<ParticleSystemComponent>()[0]!;
    int impacts = 0;
    void Step(int i)
    {
        scene.Update();
        impacts += sparks.Collision.CollidedSeeds.Count;
        foreach (var spark in sparks.Particles)
            if (spark.Position.Y < -1.91f) throw new InvalidOperationException(
                $"Spark crossed platform at frame {i}, position {spark.Position}, velocity {spark.Velocity}");
    }
    int capture = (int)MathF.Round(134 * fps / 60f);
    for (int i = 0; i < capture; ++i) Step(i);
    Check(impacts > 0 && sparks.ParticleCount > 0, "animated sword sparks hit platform");
    camera.UpdateRenderData();
    Graphics.BeginFrame();
    RenderStats.BeginFrame();
    try { camera.Render(); }
    finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
    var stats = RenderStats.Last;
    var pixels = new byte[width * height * 4];
    target.MainTexture.GetData<byte>(pixels);
    int bright = 0;
    for (int i = 0; i < pixels.Length; i += 4)
        if (pixels[i + 1] > 150 && pixels[i + 2] > 200) ++bright;
    Check(bright > 1000, "battle color readback");
    // The offscreen camera's first row is the bottom of the game view.
    var rows = new byte[pixels.Length];
    for (int y = 0; y < height; ++y)
        pixels.AsSpan(y * width * 4, width * 4).CopyTo(rows.AsSpan((height - y - 1) * width * 4));
    XEngine.Runtime.Capture.PngEncoder.Write(Path.Combine(Path.GetTempPath(), "battle.png"), rows, width, height);
    Check(stats.SpriteParticles > 0 && stats.SpriteParticleBatches == 1 && stats.EffectRibbons2D == 6 &&
        stats.NormalLightGroups2D == 1, "animated blade, slash, lightning, target, platform, sprites and lighting");
    for (int i = capture; i < 16 * fps; ++i) Step(i);
    Check(impacts > 100, $"ten swing cycles at {fps} fps without ground penetration");
    }
    finally { Time.TimeStack.Pop(); }
}

Application.IsPlaying = true;
Time.TimeStack.Push(new TimeData { DeltaTime = 1f / 60, UnscaledDeltaTime = 1f / 60 });
GraphicsBackendSelection.Preferred = GraphicsBackend.Metal;
Graphics.Initialize(debug: false);
try { Atlas(); Simulation(); Preview(); Pixels(); Battle(30); Battle(120); Battle(60); RoundTrip(); }
finally { Graphics.FlushDeferredDisposes(); Graphics.Dispose(); Time.TimeStack.Pop(); }
