// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Reflection;
using System.Threading;
using XEngine.Echo;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.GUI;
using XEngine.PaperUI;
using XEngine.Quill;
using Sample = XEngine.Samples.BeaconKeep;

internal static class BeaconPackageProbe
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    public static void Install()
    {
        const string id = "com.xengine.feature.2d";
        string root = Directory.CreateTempSubdirectory("beacon-install-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "Assets"));
        var project = Project.Open(root);
        var previous = PackageManager.BuiltInPackagesPathOverride;
        try
        {
            PackageManager.BuiltInPackagesPathOverride = Path.GetFullPath("../..");
            PackageCatalogEntry Feature() => PackageCatalog.Build(project).Entries.Find(p => p.Name == id)
                ?? throw new InvalidOperationException("2D Feature missing from catalog.");
            var available = Feature();
            Check(available.State == PackageInstallState.Available && available.HasSamples,
                  "2D Feature offers samples before install");
            var result = PackageOperations.Install(project, id, available.Metadata!.Version);
            if (!result.Success) throw new InvalidOperationException(result.Message);
            var installed = Feature();
            var sample = installed.Metadata!.Samples.Find(s => s.DisplayName == "Beacon Keep")
                ?? throw new InvalidOperationException("Beacon Keep missing from 2D Feature.");
            var source = Path.Combine(installed.Resolved!.ResolvedRoot, sample.Path);
            Check(installed.IsDirectDependency && installed.HasSamples &&
                  File.Exists(Path.Combine(source, "Scenes", "BeaconKeepDemo.scene")) &&
                  File.Exists(Path.Combine(source, "Scenes", "BeaconWorld.scene")) &&
                  File.Exists(Path.Combine(source, "Resources", "BeaconKeep", "Landmarks.png")) &&
                  File.Exists(Path.Combine(source, "Scripts", "TwinArenas2D.cs")) &&
                  File.Exists(Path.Combine(source, "Resources", "BeaconKeep", "Actors.png")) &&
                  !Directory.Exists(Path.Combine(project.AssetsPath, "Samples")),
                  "2D Feature installs Beacon Keep into cache and leaves Assets untouched");

            // Keep the registry request pending without depending on network timing.
            var panel = new PackageManagerPanel();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(PackageManagerPanel).GetField("_refreshing", flags)!.SetValue(panel, true);
            Check(panel.CanImportSample(installed) && !panel.CanImportSample(available),
                  "Only installed samples can be imported while the catalog refreshes");
            typeof(PackageManagerPanel).GetField("_operating", flags)!.SetValue(panel, true);
            Check(!panel.CanImportSample(installed), "Do not start a second import during a package operation");
        }
        finally { PackageManager.BuiltInPackagesPathOverride = previous; }
    }

    private sealed class SheetBackend(Guid id, Texture2D texture, Guid props, Texture2D landmarks, Guid pass, Texture2D crossing, Guid sky, Texture2D vista) : AssetBackendBase
    {
        protected override EngineObject? LoadFresh(Guid assetId) => assetId == id ? texture : assetId == props ? landmarks :
            assetId == pass ? crossing : assetId == sky ? vista : null;
    }

    public static void Play(string name, int slot, bool render = false)
    {
        if (!render) { PlayScene(name, slot, false); return; }
        var previous = AssetDatabase.Current;
        using var sheet = Texture2D.FromFile("../../com.xengine.feature.2d/Samples~/BeaconKeep/Resources/BeaconKeep/Actors.png", true, true);
        using var landmarks = Texture2D.FromFile("../../com.xengine.feature.2d/Samples~/BeaconKeep/Resources/BeaconKeep/Landmarks.png", true, true);
        using var crossing = Texture2D.FromFile("../../com.xengine.feature.2d/Samples~/BeaconKeep/Resources/BeaconKeep/Crossing.png", true, true);
        using var vista = Texture2D.FromFile("../../com.xengine.feature.2d/Samples~/BeaconKeep/Resources/BeaconKeep/Twilight.png", true, true);
        var pass = Guid.NewGuid();
        var sky = Guid.NewGuid();
        var id = Guid.NewGuid();
        var props = Guid.NewGuid();
        try
        {
            AssetDatabase.Current = new SheetBackend(id, sheet, props, landmarks, pass, crossing, sky, vista);
            GameResources.Initialize(new() { ["BeaconKeep/Actors"] = id, ["BeaconKeep/Landmarks"] = props,
                ["BeaconKeep/Crossing"] = pass, ["BeaconKeep/Twilight"] = sky });
            PlayScene(name, slot, true);
            PlayScene(name, slot, true, takeOver: true);
            World();
        }
        finally
        {
            GameResources.Initialize(new());
            AssetDatabase.Current = previous;
        }
    }

    private static void World()
    {
        InputInjector.Reset();
        string text = File.ReadAllText("../../com.xengine.feature.2d/Samples~/BeaconKeep/Scenes/BeaconWorld.scene")
            .Replace(", XEngine.Samples.BeaconKeep\"", ", XEngine.Editor.Test\"");
        using var scene = Serializer.Deserialize<Scene>(EchoObject.ReadFromString(text))!;
        GameObject[] roots = [.. scene.RootObjects];
        var world = roots[0].GetComponent<Sample.BeaconWorld2D>()!;
        var camera = roots[0].GetComponent<Camera>()!;
        using var surface = new RenderTexture(960, 540, true, [TextureImageFormat.Color4bSrgb]);
        camera.Target = surface;
        scene.Enable();
        void Tick(int frames = 1)
        {
            for (int i = 0; i < frames; i++)
            {
                scene.FixedUpdate();
                scene.Update();
                EngineObject.FlushDestroyed();
                InputInjector.NewFrame();
            }
        }
        void Click(int x, int y = 52, int button = 0)
        {
            InputInjector.SetMousePosition(new(x, y));
            InputInjector.SetMouseButton(button, true);
            Tick();
            InputInjector.SetMouseButton(button, false);
            Tick();
        }
        byte[] Draw(string name)
        {
            var view = world.Dungeon?.GetComponent<Camera>() ?? camera;
            view.UpdateRenderData();
            var renderer = new PaperRenderer();
            renderer.Initialize(960, 540);
            renderer.UpdateProjection(960, 540, XEngine.Editor.GUI.RenderTargetPreview.RequiresYFlip);
            renderer.SetRenderTarget(surface.frameBuffer);
            var paper = new Paper(renderer, 960, 540, new FontAtlasSettings());
            Graphics.BeginFrame();
            RenderStats.BeginFrame();
            try
            {
                view.Render();
                paper.BeginFrame(.016f, 1);
                scene.OnGui(paper);
                paper.EndFrame();
            }
            finally
            {
                RenderStats.EndFrame();
                Graphics.EndFrameAndWait();
                XEngine.Editor.Core.EditorSurfaceHost.DisposePaper(paper, renderer);
            }
            var rgba = new byte[960 * 540 * 4];
            surface.MainTexture.GetData<byte>(rgba);
            int grass = 0;
            for (int i = 0; i < rgba.Length; i += 4)
                if (rgba[i + 1] > 110 && rgba[i + 1] > rgba[i] && rgba[i + 1] > rgba[i + 2]) grass++;
            Check(world.Dungeon != null || grass > 20000, $"visible Tilemap {name}, grass={grass}");
            return rgba;
        }
        Tick(5);
        var land = world.Ground;
        Check(land.CellCount == 60 * 38 && land.ChunkCount == 4 && !land.IsWalkable(0, 0)
            && !land.IsWalkable(20, 13) && land.IsWalkable(20, 12) && !land.IsWalkable(10, 13), "map, river, bridge and village footprint");
        Draw("follow");
        // Inspect the center of the road through both ends of each bridge at 64 pixels per tile.
        var position = camera.Transform.Position;
        float size = camera.OrthographicSize;
        camera.OrthographicSize = 540f / 64;
        foreach (var (x, y) in new[] { (20, 12), (37, 12), (20, 25), (37, 25) })
        {
            camera.Transform.Position = new(x + .5f, y + .5f, position.Z);
            var pixels = Draw($"bridge-{x}-{y}");
            int wood = 0, seam = 0;
            for (int col = 480 - 128; col <= 480 + 128; col++)
            {
                int idx = (270 * 960 + col) * 4;
                if (pixels[idx] > 120 && pixels[idx + 1] < 161 && pixels[idx + 2] < 90) wood++;
                if (pixels[idx] < 90 && pixels[idx + 1] < 50 && col >= 596 && col <= 600) seam++;
            }
            Check(wood > 140 && seam == 0, $"timber bridge ({x}, {y}) with open ends, deck={wood} seam={seam}");
        }
        camera.OrthographicSize = size;
        camera.Transform.Position = position;
        Click(720, 41);
        Check(world.Overview, "map overview button");
        Draw("overview");
        Click(283, 269);
        Check(!world.Traveler.HasPath, "lake blocks map destination");
        Click(463, 370);
        Tick(20);
        Check(world.Traveler.HasPath, "point and click on terrain");
        Click(463, 370, 1);
        Check(!world.Traveler.HasPath, "right click cancels travel");
        Click(463, 161); // Lookout sign.
        int bridgeTicks = 0;
        for (int i = 0; i < 400; i++)
        {
            Tick();
            if (world.Traveler.Speed == 4 && world.Traveler.HasPath) bridgeTicks++;
        }
        Check(bridgeTicks > 20 && world.Traveler.Speed == 9, "slower crossing, normal travel resumes on the bank");
        Check(land.WorldToCell(world.Traveler.Transform.Position) == new XEngine.Vector.Int2(28, 25), "reachable tower");
        Click(665, 309); // Shrine sign.
        Tick(400);
        Check(land.WorldToCell(world.Traveler.Transform.Position) == new XEngine.Vector.Int2(46, 12), "reachable shrine");
        Click(261, 309); // Village sign.
        Tick(550);
        Check(land.WorldToCell(world.Traveler.Transform.Position) == new XEngine.Vector.Int2(10, 12), "return to village");
        long searches = land.GetPathSearchCount();
        Click(699, 211); // The purple fortress in the 960 x 540 overview.
        for (int i = 0; i < 800 && world.Dungeon == null; i++) Tick();
        Tick(12);
        Check(land.GetPathSearchCount() == searches + 1 && world.Dungeon?.Flow?.Current?.Id == "hall"
             && world.Dungeon.Preview && !world.Dungeon.AutoPlay && !camera.Enabled && !land.EnabledInHierarchy,
             "one path search to enter manual side-scrolling dungeon");
        Check(world.Dungeon!.Flow!.Player!.Maximum == 150 && world.Dungeon.Flow.Player.GetComponent<CombatMotor2D>()!.Speed > 5 &&
              world.Traveler.Speed == 9, "village supplies, tower scouting and shrine blessing");
        Draw("chest");
        var manual = world.Dungeon.Flow;
        void Pick(float x, float y)
        {
            var point = Sample.BeaconArt.Project(world.Dungeon!.GetComponent<Camera>()!, new(x, y), 960, 540);
            Check(point.X is >= 0 and < 960 && point.Y is >= 0 and < 540, $"prop visible at {x} {y}");
            Click((int)point.X, (int)point.Y);
        }
        Tick(370);
        Check(manual.Data.Gold == 0, "dismissal-free hints never advance the player");
        Pick(-26, -2.55f);
        Tick(35);
        Check(manual.Data.Gold == 10 && manual.Data.Count("sun") == 1, "clicking the chest grants the key");
        Pick(-21, -3);
        Tick(64);
        Check(manual.Player!.Transform.Position.X is > -24 and < -18 && manual.Current?.Id == "hall", "walk over planks before room switch");
        Draw("span");
        Tick(90);
        Check(manual.Current?.Id == "beacon" && manual.Data.Checkpoint != "Light beacon", "reached far bank on foot");
        Pick(-13.05f, -.58f);
        Tick(150);
        Check(manual.Data.Checkpoint == "Light beacon", "clicking the beacon jumps onto the platform");
        Draw("altar");
        Pick(-7.25f, -1.7f);
        Tick(145);
        Check(manual.Current?.Id == "keep" && manual.Data.Count("sun") == 0 && manual.State == LevelState2D.Fighting,
              "one click opens the door and walks into battle");
        Draw("battle");
        Click(751, 41);
        Tick(35);
        Check(world.Dungeon == null && !world.Cleared && camera.Enabled && land.EnabledInHierarchy, "exit to map without victory");
        Draw("castle");
        Click(600, 42);
        Tick(12);
        Pick(-21, -3);
        Tick(170);
        Check(world.Dungeon!.Flow is { Current.Id: "beacon", Data.Gold: 10 } && !world.Dungeon.AutoPlay,
            "first click on bridge picks up the key and walks to the far bank");
        Click(751, 41);
        Tick(35);
        Click(600, 42);
        Tick(12);
        var leap = world.Dungeon!.Flow!;
        InputInjector.Press(KeyCode.Right);
        for (int i = 0; i < 160 && leap.Player!.Transform.Position.X < -19.5f; i++) Tick();
        Click(800, 270, 2);
        float traveled = 0;
        bool airborne = false;
        for (int i = 0; i < 70; i++)
        {
            var before = leap.Player!.Transform.Position;
            Tick();
            var afterJump = leap.Player.Transform.Position;
            if (afterJump.X is >= -18 and < -17.6f && afterJump.Y > -1.8f) airborne = true;
            traveled = MathF.Max(traveled, before.X - afterJump.X);
        }
        InputInjector.Release(KeyCode.Right);
        Tick();
        Check(airborne && leap.Player!.GetComponent<CharacterController2D>()!.IsGrounded &&
              leap.Current?.Id == "beacon" && traveled < .12f,
            $"jumping over the end of the bridge reaches the far bank without snapping back, in {leap.Current?.Id} at {leap.Player!.Transform.Position} back={traveled}");
        Check(leap.Data.Checkpoint != "Light beacon", "landing under the platform does not light the beacon");
        Click(800, 270, 2);
        Tick(65);
        Check(leap.Data.Checkpoint == "Light beacon", "jump through to the altar after crossing in midair");
        InputInjector.Press(KeyCode.Right);
        for (int i = 0; i < 110 && leap.Player.Transform.Position.X < -6.6f; i++) Tick();
        Click(800, 270, 2);
        for (int i = 0; i < 70 && leap.Current?.Id == "beacon"; i++) Tick();
        InputInjector.Release(KeyCode.Right);
        Check(leap.State == LevelState2D.Fighting && leap.Player.Transform.Position.X > -3,
            $"jump past the open gate and keep the landing position, in {leap.Current?.Id} at {leap.Player.Transform.Position}");
        Click(751, 41);
        Tick(35);
        Click(600, 42);
        Tick(12);
        var run = world.Dungeon!;
        Check(run.Flow?.Current?.Id == "hall" && run.Flow.Data.Gold == 0, "fresh re-entry");
        run.GetComponent<Sample.TwinArenas2D>()!.AutoPlay = true;
        bool span = false, altar = false, arena = false;
        for (int i = 0; i < 1800 && run.Flow!.State != LevelState2D.Completed; i++)
        {
            Tick();
            float x = run.Flow.Player!.Transform.Position.X;
            if (!span && x is >= -21 and < -20) span = true;
            if (!altar && x is >= -11 and < -10) altar = true;
            if (!arena && run.Flow.State == LevelState2D.Fighting && run.GetComponent<Sample.TwinArenas2D>()!.Arena.Alive == 2)
            {
                Draw("encounter");
                Check(RenderStats.Last.EffectRibbons2D >= 3, "all three life bars visible at 16:9");
                arena = true;
            }
        }
        Check(span && altar && arena, "complete bridge, beacon and encounter visible");
        Check(run.Flow!.State == LevelState2D.Completed && run.Flow.Data.Gold == 60, "world dungeon reaches boss victory");
        Click(246, 42);
        Tick(8);
        GameObject[] after = [.. scene.RootObjects];
        Check(world.Cleared && world.Dungeon == null && camera.Enabled && after.Length == 2, $"map restored, roots={after.Length}");
        scene.Disable();
        InputInjector.Reset();
    }

    private static void TakeOver(Scene scene, Sample.TwinArenas2D game)
    {
        var player = game.Arena.Player!;
        var motor = player.GetComponent<CombatMotor2D>()!;
        var combat = player.GetComponent<Combatant2D>()!;
        var body = combat.Receiver!.FlashSprite!;
        var animator = combat.Animator!;
        void Tick()
        {
            scene.Update();
            scene.FixedUpdate();
            InputInjector.NewFrame();
        }
        Check(game.AutoPlay && motor.LockTarget != null, "preview initially targets a live enemy");
        float x = player.Transform.Position.X;
        InputInjector.Press(KeyCode.Left);
        var strides = new System.Collections.Generic.HashSet<Sprite>();
        for (int n = 0; n < 22; n++)
        {
            Tick();
            if (animator.Animation == "Run") strides.Add(body.DisplayedSprite!);
        }
        Check(!game.AutoPlay && motor.LockTarget == null && motor.Facing.X < 0 && body.FlipX &&
              player.Transform.Position.X < x - 1, "manual control releases demo lock and mirrors left");
        Check(strides.Count == 4, $"four distinct running sprites, got {strides.Count}");
        InputInjector.Release(KeyCode.Left);
        InputInjector.Press(KeyCode.D);
        Tick();
        Tick();
        Check(!body.FlipX && motor.Facing.X > 0, "sprite turns with movement");
        InputInjector.Release(KeyCode.D);
        InputInjector.Press(KeyCode.J);
        Tick();
        InputInjector.Release(KeyCode.J);
        var windup = body.DisplayedSprite;
        Check(animator.TimelineControlled && animator.Animation == "Slash", "weapon takes over pose");
        for (int n = 0; n < 6; n++) Tick();
        Check(combat.Frame is >= 5 and < 11 && body.DisplayedSprite != windup && animator.Frame == 1,
              "slash sprite coincides with the active hit window");
        for (int n = 0; n < 22; n++) Tick();
        Check(!animator.TimelineControlled && animator.Animation == "Idle", "return to idle after recovery");
        float floor = player.Transform.Position.Y;
        InputInjector.SetMousePosition(new(120, 180));
        InputInjector.SetMouseButton(2, true);
        Tick();
        InputInjector.SetMouseButton(2, false);
        for (int n = 0; n < 5; n++) Tick();
        InputInjector.SetMouseButton(0, true);
        Tick();
        Check(player.Transform.Position.Y > floor + .45f && motor.Facing.X < 0 && animator.Animation == "Slash",
              "mouse jump and left-facing air slash");
        float airX = player.Transform.Position.X;
        for (int n = 0; n < 20; n++) Tick();
        Check(player.Transform.Position.X < airX - .35f, "hold mouse to move");
        InputInjector.SetMouseButton(0, false);
        for (int n = 0; n < 5; n++) Tick();
        InputInjector.SetMousePosition(new(425, 190));
        InputInjector.SetMouseButton(1, true);
        // The press can be released between two physics ticks on a high-refresh display.
        scene.Update();
        InputInjector.NewFrame();
        InputInjector.SetMouseButton(1, false);
        Tick();
        // FixedUpdate chooses the facing. LateUpdate applies it to the sprite.
        scene.Update();
        Check(motor.Facing.X > 0 && !body.FlipX && animator.Animation == "Cast" && player.Transform.Position.Y > floor + .5f,
              $"aim right and shoot while airborne facing={motor.Facing} flip={body.FlipX} pose={animator.Animation} height={player.Transform.Position.Y - floor}");
    }

    private static void PlayScene(string name, int slot, bool render, bool takeOver = false)
    {
        InputInjector.Reset();
        string path = $"../../com.xengine.feature.2d/Samples~/BeaconKeep/Scenes/{name}.scene";
        // CombatProbe compiles both legacy samples and the packaged assembly into one executable.
        string text = File.ReadAllText(path).Replace(", XEngine.Samples.BeaconKeep\"", ", XEngine.Editor.Test\"");
        using var scene = Serializer.Deserialize<Scene>(EchoObject.ReadFromString(text))!;
        GameObject[] roots = [.. scene.RootObjects];
        if (roots is not [var eye]) throw new InvalidOperationException(name + " must have one camera root.");
        var demo = eye.GetComponent<Sample.BeaconKeep2D>()!;
        var camera = eye.GetComponent<Camera>()!;
        bool preview = slot == 2;
        Check(demo is not null && camera is not null && eye.GetComponent<Sample.BeaconRenderer2D>() is not null &&
              demo.Slot == slot && demo.TopDown == (slot == 1) && demo.Preview == preview && demo.AutoPlay == preview,
              name + " serialized camera and mode");
        string root = Path.Combine(Path.GetTempPath(), "beacon-" + Guid.NewGuid().ToString("N"));
        demo!.SaveDirectory = root;
        var previous = QualitySettings.PipelineOverride;
        if (render) _ = StandardPipelineAssignment.GraphicsDefault;
        using var texture = render ? new RenderTexture(480, 320, true, [TextureImageFormat.Color4bSrgb]) : null;
        camera!.Target = texture;
        scene.Enable();
        bool drawn = false;
        int presses = 0, step = 0;
        Interaction2D? clicked = null;
        bool landed = false, onBridge = false;
        float startX = 0, startY = 0;
        for (int i = 0; i < 1800; i++)
        {
            InputInjector.NewFrame();
            if (!preview && demo.Flow?.State == LevelState2D.Exploring && step < 38)
            {
                var hero = demo.Flow.Player!;
                var motor = hero.GetComponent<CombatMotor2D>()!;
                var p = hero.Transform.Position;
                switch (step++)
                {
                    case 0:
                        startX = p.X;
                        startY = p.Y;
                        InputInjector.Press(KeyCode.Right);
                        break;
                    case 8:
                        Check(p.X > startX + .3f && motor.Facing.X > .9f, name + " explore right");
                        InputInjector.Release(KeyCode.Right);
                        InputInjector.Press(KeyCode.A);
                        break;
                    case 16:
                        Check(MathF.Abs(p.X - startX) < .12f && motor.Facing.X < -.9f, name + " reverse and face left");
                        InputInjector.Release(KeyCode.A);
                        if (demo.TopDown) InputInjector.Press(KeyCode.Up);
                        break;
                    case 24 when demo.TopDown:
                        Check(p.Y > startY + .3f && motor.Facing.Y > .9f, name + " explore up");
                        InputInjector.Release(KeyCode.Up);
                        InputInjector.Press(KeyCode.S);
                        break;
                    case 32 when demo.TopDown:
                        Check(MathF.Abs(p.Y - startY) < .12f && motor.Facing.Y < -.9f, name + " explore down");
                        InputInjector.Release(KeyCode.S);
                        break;
                    case 37:
                        Check(MathF.Abs(p.X - startX) < .12f && MathF.Abs(p.Y - startY) < .12f, name + " stop on release");
                        break;
                }
            }
            else if (!preview && demo.Flow?.State == LevelState2D.Exploring)
            {
                InputInjector.SetMouseButton(0, false);
                var hero = demo.Flow.Player!;
                if (hero.Transform.Position.Y > -1.2f && hero.GetComponent<CharacterController2D>()!.IsGrounded) landed = true;
                if (!demo.TopDown)
                {
                    var position = hero.Transform.Position;
                    if (position.X is > -22 and < -20 && MathF.Abs(position.Y + 2.6f) < .12f) onBridge = true;
                    // Walk up to the chest, cross the span and climb without touching any UI.
                    InputInjector.Press(KeyCode.Right);
                    if (position.X is > -13.6f and < -13.3f) InputInjector.Press(KeyCode.Space);
                    else InputInjector.Release(KeyCode.Space);
                }
                else foreach (var obj in demo.Flow.Current!.Objects)
                {
                    if (obj.Used) continue;
                    if (obj != clicked)
                    {
                        clicked = obj;
                        float scale = MathF.Min(Screen.Width / 530f, Screen.Height / 410f);
                        InputInjector.SetMousePosition(new((int)(Screen.Width * .5f - 93 * scale), (int)(32 * scale)));
                        InputInjector.SetMouseButton(0, true);
                        presses++;
                    }
                    break;
                }
            }
            scene.Update();
            scene.FixedUpdate();
            if (demo.Flow?.State == LevelState2D.Loading) Thread.Sleep(1);
            var arena = eye.GetComponent<Sample.TwinArenas2D>()?.Arena;
            if (arena?.State == EncounterState2D.Fighting && arena.Alive >= 2)
            {
                if (!preview) break;
                if (takeOver)
                {
                    TakeOver(scene, eye.GetComponent<Sample.TwinArenas2D>()!);
                    drawn = true;
                    break;
                }
                if (texture is not null && !drawn)
                {
                    Check(arena.Player!.GetComponent<Combatant2D>()?.Animator?.CurrentClip != null &&
                          arena.Player.GetComponent<HitGroup2D>()!.FlashSprite!.DisplayedSprite?.Texture.Res!.Width == 1254,
                          "Beacon Keep plays clips from the shared fighter sheet");
                    Check(StandardRenderPipeline.Default.RendererKind == RendererKind.Renderer2D, "sample activates Renderer2D");
                    camera.UpdateRenderData();
                    var renderer = new PaperRenderer();
                    renderer.Initialize(480, 320);
                    renderer.UpdateProjection(480, 320, XEngine.Editor.GUI.RenderTargetPreview.RequiresYFlip);
                    renderer.SetRenderTarget(texture.frameBuffer);
                    var paper = new Paper(renderer, 480, 320, new FontAtlasSettings());
                    Graphics.BeginFrame();
                    RenderStats.BeginFrame();
                    try
                    {
                        camera.Render();
                        paper.BeginFrame(.016f, 1);
                        scene.OnGui(paper);
                        paper.EndFrame();
                    }
                    finally
                    {
                        RenderStats.EndFrame();
                        Graphics.EndFrameAndWait();
                        XEngine.Editor.Core.EditorSurfaceHost.DisposePaper(paper, renderer);
                    }
                    var pixels = new byte[480 * 320 * 4];
                    texture.MainTexture.GetData<byte>(pixels);
                    int blue = 0, red = 0, gold = 0;
                    for (int j = 0; j < pixels.Length; j += 4)
                    {
                        if (j / (480 * 4) > 270 && j / 4 % 480 is > 80 and < 193 &&
                            pixels[j] > 210 && pixels[j + 1] > 140 && pixels[j + 2] < 160) gold++;
                        if (pixels[j + 1] > 140 && pixels[j + 2] > 180) blue++;
                        if (pixels[j] > 180 && pixels[j + 1] < 160) red++;
                    }
                    Check(gold > 35, "objective text is upright at the top of the Metal target");
                    // At 480 x 320 the archer spawns beyond the right edge. The hero and melee guard are on screen.
                    var grids = scene.FindObjectsOfType<Tilemap>();
                    Check(grids.Length == 2 && grids[0]!.GetComponent<TilemapCollider2D>() != null &&
                          grids[1]!.GetComponent<TilemapCollider2D>() != null && grids[0]!.CellCount + grids[1]!.CellCount == 26,
                          "side-scrolling ground and one-way ledges use Tilemap collision");
                    Check(red > 30 && blue > 30 && RenderStats.Last.EffectRibbons2D >= 2,
                          $"Beacon Keep actors with life bars blue={blue} red={red} ribbons={RenderStats.Last.EffectRibbons2D}");
                    drawn = true;
                }
            }
            if (demo.Flow?.State == LevelState2D.Completed) break;
        }
        var flow = demo.Flow!;
        if (takeOver)
            Check(drawn && flow.State != LevelState2D.Completed, "took control during battle");
        else if (preview)
            Check(flow.State == LevelState2D.Completed && flow.Data.Gold == 60 && flow.Data.Rank == 2 &&
                  !flow.AutoSave && !flow.Continue && (!render || drawn), "preview completes from a fresh start");
        else
            Check((demo.TopDown ? presses == 5 : landed && onBridge && presses == 0) && flow.Current?.Id == "keep" && flow.Data.Checkpoint == "Light beacon" &&
                  flow.Current.Encounter?.State == EncounterState2D.Fighting,
                  $"{name} interactions reach battle, clicks={presses} room={flow.Current?.Id} checkpoint={flow.Data.Checkpoint} flags={string.Join(",", flow.Data.Flags)} position={flow.Player?.Transform.Position} landed={landed}");
        if (render && preview && !takeOver)
        {
            void Button(int x, bool down)
            {
                InputInjector.NewFrame();
                InputInjector.SetMousePosition(new(x, 31));
                InputInjector.SetMouseButton(0, down);
                scene.Update();
                scene.FixedUpdate();
            }
            Button(139, true);
            Button(139, false);
            Check(flow.State == LevelState2D.Exploring && flow.Current?.Id == "hall" &&
                  flow.Data.Gold == 0 && !eye.GetComponent<Sample.TwinArenas2D>()!.AutoPlay,
                  "preview replay starts a fresh manual run without saving");
            for (int n = 0; n < 8; n++) Button(400, false);
            var hero = flow.Player!;
            var group = hero.GetComponent<HitGroup2D>()!;
            Button(366, true);
            Check(group.Guard == Guard2D.Block, "hold guard button");
            Button(400, false);
            Check(group.Guard == Guard2D.Open, "release guard button");
            float y = hero.Transform.Position.Y;
            Button(225, true);
            for (int n = 0; n < 5; n++) Button(241, false);
            Check(hero.Transform.Position.Y > y + .5f && !hero.GetComponent<CombatMotor2D>()!.Attacking,
                  "jump button lifts player without also attacking");
            Button(283, true);
            Check(group.Guard == Guard2D.Invulnerable, "dodge button grants invulnerability");
            Button(313, false);
        }
        flow.OnApplicationQuit();
        scene.Disable();
        Check(ReferenceEquals(previous, QualitySettings.PipelineOverride) &&
              File.Exists(new ProgressStore(root).FileFor(slot)) == !preview, name + " restores renderer and honors save mode");
    }
}
