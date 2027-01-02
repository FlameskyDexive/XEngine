// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

internal static class MotionChecks
{
    public static void Run(Action<string, Action> measure)
    {
        var scene = Scene.Current!;
        CheckNavigation(scene, measure);
        var visual = new GameObject("Locomotion");
        var sprite = visual.AddComponent<SpriteRenderer>();
        var driver = visual.AddComponent<Animator2D>();
        Check(visual.GetComponent<Animator>() is null, "motion must be standalone");
        var character = new GameObject("Character");
        character.Transform.Position = new(100, 2, 0);
        character.AddComponent<BoxCollider2D>();
        var controller = character.AddComponent<CharacterController2D>();
        driver.MotionSource = character;
        driver.ReferenceSpeed = 2;
        scene.Add(visual);
        scene.Add(character);
        var floor = new GameObject("Floor");
        floor.Transform.Position = new(100, .5f, 0);
        floor.AddComponent<BoxCollider2D>().Size = new(10, 1);
        scene.Add(floor);

        string[] names = ["Idle", "Run", "Jump", "Fall", "Run_Up", "Run_UpLeft", "Run_Right", "Idle_UpLeft",
            "Idle_Up", "Idle_Down", "Walk_Down", "Attack"];
        var clips = new AnimationClip[names.Length];
        var frames = new Sprite[names.Length];
        var references = new AssetRef<AnimationClip>[names.Length];
        for (int i = 0; i < names.Length; ++i)
        {
            frames[i] = new Sprite { Name = names[i] };
            var clip = new AnimationClip
            {
                Name = names[i],
                Duration = .1f,
                Wrap = names[i] == "Attack" ? AnimationWrapMode.Once : AnimationWrapMode.Loop
            };
            clip.SpriteTracks.Add(new AnimationClip.SpriteTrack { Keys = [new(0, frames[i])] });
            clips[i] = clip;
            references[i] = clip;
        }
        driver.Clips = references;
        void Tick()
        {
            driver.Update();
            driver.Advance(1f / 60f);
        }
        bool Playing(string name) => driver.CurrentClip?.Name == name;

        controller.Move(new(0, -1), .25f);
        Tick();
        Check(Playing("Idle") && driver.IsGrounded && !driver.IsMoving, "grounded idle");
        controller.Move(new(-.5f, 0), .125f);
        Tick();
        Check(Playing("Run") && sprite.FlipX && driver.IsMoving, "mirrored platformer run");
        Check(Near(driver.Velocity.X, -4) && Near(driver.PlaybackSpeed, 2), "speed matching");
        float phase = driver.FrameProgress;
        driver.ReferenceSpeed = 4;
        Tick();
        Check(ReferenceEquals(driver.CurrentClip, clips[1]) && Near(driver.PlaybackSpeed, 1) && driver.FrameProgress > phase,
            "changing the rate preserves the phase");
        driver.ReferenceSpeed = 2;
        controller.Move(new(0, 1), .2f);
        Tick();
        Check(Playing("Jump") && sprite.FlipX && !driver.IsGrounded, "airborne facing");
        controller.Move(default);
        Tick();
        Check(Playing("Jump"), "no idle flash at jump apex");
        controller.Move(new(0, -.1f), .2f);
        Tick();
        Check(Playing("Fall") && ReferenceEquals(sprite.Sprite.Res, frames[3]), "fall sprite");

        controller.MotionMode = CharacterMotionMode2D.TopDown;
        controller.Move(new(-.2f, 0), .2f);
        Tick();
        Check(Playing("Run_Right") && sprite.FlipX, "mirror a missing left direction");
        controller.Move(new(-.2f, .4f), .2f);
        Tick();
        Check(Playing("Run_Up") && !sprite.FlipX && Near(driver.Direction.Y, 1), "automatic four-way");
        driver.Mode = Animator2DMode.TopDown8;
        Tick();
        Check(Playing("Run_UpLeft") && !sprite.FlipX && driver.Direction.X < 0, "eight-way diagonal");
        controller.Move(default);
        Tick();
        Check(Playing("Idle_UpLeft") && !driver.IsMoving, "keep facing after stop");
        driver.FollowMotion = false;
        controller.Move(new(0, -.5f), .25f);
        Tick();
        Check(Playing("Idle_UpLeft") && Near(driver.Direction.Y, -1), "measurement only");
        Check(!driver.Play("Unknown") && Playing("Idle_UpLeft"), "unavailable clip");
        Check(driver.Play("aTtaCk") && driver.CurrentClip!.Wrap == AnimationWrapMode.Once,
            "named playback uses authored wrap with FollowMotion off");
        driver.FollowMotion = true;
        Tick();
        Check(Playing("Attack"), "do not interrupt an action");
        for (int i = 0; i < 10; ++i) Tick();
        Check(Playing("Walk_Down"), "resume after action");
        driver.Play(clips[11]);
        Tick();
        Check(Playing("Attack"), "external action priority");
        for (int i = 0; i < 10; ++i) Tick();
        Check(Playing("Walk_Down"), "resume after external action");
        controller.Move(default);
        controller.Enabled = false;
        Tick();
        Check(Playing("Idle_Down") && Near(driver.Speed, 0), "disabled source");
        controller.Enabled = true;

        var gridObject = new GameObject("Motion grid");
        gridObject.Transform.Position = new(200, 0, 0);
        var grid = gridObject.AddComponent<NavigationGrid2D>();
        grid.Size = new(5, 3);
        scene.Add(gridObject);
        var npc = new GameObject("NPC");
        npc.Transform.Position = new(200.5f, 1.5f, 0);
        npc.AddComponent<BoxCollider2D>().Size = new(.6f, .6f);
        var mover = npc.AddComponent<CharacterController2D>();
        var agent = npc.AddComponent<NavMeshAgent2D>();
        agent.Grid = grid;
        agent.AutoRepath = false;
        agent.Speed = 12;
        scene.Add(npc);
        var door = new GameObject("Door");
        door.Transform.Position = new(202.5f, 1.5f, 0);
        door.AddComponent<BoxCollider2D>().Size = new(.9f, .9f);
        scene.Add(door);
        driver.MotionSource = npc;
        driver.Mode = Animator2DMode.Auto;
        Check(agent.SetDestination(grid.GetCellCenterWorld(4, 1)), "agent path");
        agent.FixedUpdate();
        Tick();
        Check(Playing("Run_Right") && !sprite.FlipX && Near(driver.Speed, agent.Velocity.X), "follow agent");
        agent.IsStopped = true;
        Tick();
        Check(Playing("Idle") && !driver.IsMoving, "paused agent");
        agent.IsStopped = false;
        for (int i = 0; i < 32; ++i) agent.FixedUpdate();
        Tick();
        Check(agent.IsBlocked && driver.IsBlocked && Playing("Idle"), "blocked agent");
        door.Transform.Position += new Float3(0, 4, 0);
        for (int i = 0; i < 32; ++i) agent.FixedUpdate();
        agent.Update();
        Tick();
        Check(!agent.HasPath && !driver.IsBlocked && !driver.IsMoving, "agent arrived");

        var leftCell = grid.GetCellCenterWorld(3, 1);
        var rightCell = grid.GetCellCenterWorld(4, 1);
        // Exercise the actual component registry. FixedUpdate can run zero, one or several
        // times before the agent's Update clears the arrival velocity and Animator2D samples it.
        agent.Speed = 1.1f / Time.FixedDeltaTime;
        Check(agent.SetDestination(grid.GetCellCenterWorld(4, 2)), "final turn");
        scene.FixedUpdate();
        scene.Update();
        Check(!agent.HasPath && !driver.IsMoving && Playing("Idle_Up") && Near(driver.Direction.Y, 1),
            "arrival retains final turn after Update");
        agent.IsStopped = true;
        mover.MoveTopDown(new(-.1f, 0), Time.FixedDeltaTime);
        scene.Update();
        Check(Playing("Run_Right") && sprite.FlipX && driver.IsMoving, "manual movement after navigation");
        scene.Update();
        Check(driver.IsMoving && mover.HasMoveThisStep, "zero physics steps retain the latest sample");
        scene.FixedUpdate();
        scene.Update();
        Check(!mover.HasMoveThisStep && !driver.IsMoving && driver.Direction.X < 0, "key release without a zero move");
        scene.FixedUpdate();
        mover.MoveTopDown(new(0, -.1f), Time.FixedDeltaTime);
        scene.FixedUpdate();
        scene.Update();
        Check(!driver.IsMoving && Playing("Idle_Down"), "manual turn before a stationary step");
        agent.IsStopped = false;
        Check(agent.SetDestination(rightCell), "navigation resumes");
        scene.FixedUpdate();
        scene.Update();
        grid.SetWalkable(4, 2, false);
        agent.Speed = 2.1f / Time.FixedDeltaTime;
        Check(agent.SetDestination(grid.GetCellCenterWorld(3, 2)), "two-segment route");
        scene.FixedUpdate();
        scene.FixedUpdate();
        scene.Update();
        Check(!agent.HasPath && !driver.IsMoving && Playing("Idle_Up"), "face final segment across multiple steps");
        grid.SetWalkable(4, 2, true);
        Check(agent.SetDestination(rightCell), "return to start");
        scene.FixedUpdate();
        scene.Update();
        agent.Speed = 1.1f / Time.FixedDeltaTime; // Complete one adjacent cell each tick.
        void Navigate()
        {
            bool left = npc.Transform.Position.X > 204;
            Check(agent.SetDestination(left ? leftCell : rightCell), "adjacent cell route");
            agent.FixedUpdate();
            agent.Update();
            Tick();
            Check(Near(npc.Transform.Position.X, left ? leftCell.X : rightCell.X)
                && sprite.FlipX == left && Playing("Idle"), "arrival animation and facing");
        }
        measure("A* + agent move + Animator2D + playback", Navigate);

        // Replacing the array refreshes the name and direction caches.
        agent.Update();
        driver.Clips = [default, clips[6], clips[9]];
        Tick();
        Check(Playing("Idle_Down") && !driver.IsMoving && !driver.Play("Attack"), "missing idle direction");
        driver.Clips[2] = clips[0];
        driver.Rebind();
        Tick();
        Check(Playing("Idle"), "explicit refresh after changing an array element");
        driver.MotionSource = character;
        driver.Mode = Animator2DMode.TopDown4;
        controller.Move(new(.1f, 0));
        Tick();
        Check(Playing("Run_Right") && driver.IsMoving, "rebind motion source");
        driver.Clips = references;
        Tick();
        measure("Animator2D.Update", driver.Update);
        measure("Animator2D + playback", Tick);
        bool right = true;
        measure("Move + directional switch + Animator2D", () =>
        {
            controller.Move(right ? new Float2(0, .125f) : new Float2(0, -.125f));
            right = !right;
            driver.Update();
        });
        measure("Move + directional switch + Animator2D + playback", () =>
        {
            controller.Move(right ? new Float2(0, .125f) : new Float2(0, -.125f));
            right = !right;
            Tick();
        });
        measure("Animator2D.Play(name) + playback", () =>
        {
            Check(driver.Play("attack"), "cached action lookup");
            Tick();
        });
    }

    private static void CheckNavigation(Scene scene, Action<string, Action> measure)
    {
        var terrain = new GameObject("Path tests");
        var grid = terrain.AddComponent<Grid>();
        grid.Layout = GridLayout.Hexagon;
        var map = terrain.AddComponent<NavigationGrid2D>();
        map.Origin = new(-8, -8);
        map.Size = new(16, 16);
        scene.Add(terrain);
        Int2 start = new(-3, -2);
        ReadOnlySpan<Int2> directions = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, -1), new(-1, 1)];
        Span<Int2> route = stackalloc Int2[10];
        foreach (var offset in directions)
        {
            var end = start + offset;
            Check(map.WorldToCell(map.GetCellCenterWorld(end.X, end.Y)) == end, "negative hex center round trip");
            Check(map.CalculatePath(start, end, route) == 2 && route[0] == start && route[1] == end
                && map.CalculatePath(end, start, route, true) == 2, "six axial neighbors and reverse");
        }
        Check(map.CalculatePath(start, start + new Int2(1, 1), route, true) == 3
            && map.CalculatePath(start, start + new Int2(-1, -1), route, false) == 3, "non-neighbor hexes");
        map.SetWalkable(-2, -2, false);
        map.SetWalkable(-3, -3, false);
        Check(map.CalculatePath(start, new(-2, -3), route, true) == 2, "hex edge does not need square corner clearance");
        grid.Layout = GridLayout.Rectangle;
        Check(map.CalculatePath(start, new(-2, -3), route, true) > 2, "square corner clearance");
        map.SetWalkable(-2, -2, true);
        map.SetWalkable(-3, -3, true);
        Check(map.CalculatePath(start, start, Span<Int2>.Empty) == -1, "same-cell empty span");

        var actor = new GameObject("Tracking agent");
        actor.Transform.Position = map.GetCellCenterWorld(start.X, start.Y);
        var agent = actor.AddComponent<NavMeshAgent2D>();
        agent.Grid = map;
        scene.Add(actor);
        var target = map.GetCellCenterWorld(3, -2);
        long count = map.GetPathSearchCount();
        Check(agent.SetDestination(target) && map.GetPathSearchCount() == ++count, "one initial search");
        bool right = false;
        measure("SetDestination within target cell", () =>
        {
            right = !right;
            float dx = right ? .2f : -.2f;
            Check(agent.SetDestination(target + new Float3(dx, 0, 0)) && Near(agent.RemainingDistance, 6 + dx),
                "same-cell endpoint and remaining distance");
        });
        Check(map.GetPathSearchCount() == count, "tracking a target inside one cell must not replan");
        target = map.GetCellCenterWorld(4, -2);
        Check(agent.SetDestination(target) && map.GetPathSearchCount() == ++count, "target crossed cell");
        map.SetWalkable(0, -2, false);
        Check(agent.SetDestination(target) && map.GetPathSearchCount() == ++count && agent.RemainingDistance > 8,
            "grid version invalidates route");
        actor.Transform.Position = map.GetCellCenterWorld(-3, 1);
        Check(agent.SetDestination(target) && map.GetPathSearchCount() == ++count, "actor left route");
        agent.AllowDiagonal = true;
        Check(agent.SetDestination(target) && map.GetPathSearchCount() == ++count, "diagonal setting invalidates route");
        agent.ResetPath();
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < .01f;
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
