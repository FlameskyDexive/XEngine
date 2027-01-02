// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

internal static class NavigationChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static NavMeshAgent2D Create(Scene scene, NavigationGrid2D grid, int x, int y)
    {
        var actor = new GameObject("Walker");
        actor.Transform.Position = grid.GetCellCenterWorld(x, y);
        var agent = actor.AddComponent<NavMeshAgent2D>();
        agent.Grid = grid;
        agent.AvoidanceEnabled = true;
        agent.Speed = 2;
        scene.Add(actor);
        agent.Update();
        return agent;
    }

    internal static void Run(Scene scene)
    {
        var time = Time.CurrentTime;
        time.Update(1f / 60);
        var ground = new GameObject("Ground");
        var floor = ground.AddComponent<Tilemap>();
        var walls = new GameObject("Walls");
        var blocks = walls.AddComponent<Tilemap>();
        scene.Add(ground);
        scene.Add(walls);
        floor.ObstacleTilemap = blocks;
        for (int i = 0; i < 6; i++) floor.SetTile(i, 0, 0);
        Span<Int2> corridor = stackalloc Int2[6];
        uint revision = floor.GridVersion;
        blocks.SetTile(3, 0, 0);
        Check(floor.CalculatePath(Int2.Zero, new Int2(5, 0), corridor) == 0 &&
            floor.HasGridChangesSince(revision, new(2, 0), new(4, 0)) &&
            !floor.HasGridChangesSince(revision, new(8, 0), new(12, 0)), "wall overlay and local invalidation");
        blocks.Clear();
        Check(floor.CalculatePath(Int2.Zero, new Int2(5, 0), corridor) == 6, "clearing wall overlay");
        var layer = new GameObject("Clearance");
        var grid = layer.AddComponent<NavigationGrid2D>();
        grid.Size = new(20, 20);
        scene.Add(layer);
        Span<Int2> cells = stackalloc Int2[64];
        var start = new Int2(2, 5);
        var end = new Int2(9, 5);
        for (int y = 0; y < 20; y++) grid.SetWalkable(5, y, y == 5);
        Check(grid.CalculatePath(start, end, cells, radius: .49f) == 8 &&
              grid.CalculatePath(start, end, cells, radius: .51f) == 0, "one-cell door");
        layer.Transform.LocalScale = new(1, 2, 1);
        Check(grid.CalculatePath(start, end, cells, radius: .8f) == 8, "non-uniform world clearance");
        layer.Transform.LocalScale = Float3.One;
        for (int y = 0; y < 20; y++) grid.SetWalkable(5, y, true);
        var agent = Create(scene, grid, 2, 5);
        Check(!agent.SetDestination(new Float3(.1f, .1f, 0)), "footprint at outer boundary");
        Check(!grid.IsWalkable(0, 0, .51f), "clearance outside bounds");
        var shortBuffer = cells[..1];
        shortBuffer[0] = new Int2(100, 101);
        Check(grid.CalculatePath(start, end, shortBuffer, radius: .25f) == -8 &&
            shortBuffer[0] == new Int2(100, 101), "radius span capacity");
        var destination = grid.GetCellCenterWorld(9, 5);
        Check(agent.SetDestination(destination), "initial route");
        long searches = grid.GetPathSearchCount();
        grid.SetWalkable(18, 18, false);
        agent.Update();
        Check(grid.GetPathSearchCount() == searches, "remote change should not repath");
        var wall = new GameObject("Moving door");
        wall.Transform.Position = grid.GetCellCenterWorld(5, 5);
        var obstacle = wall.AddComponent<NavMeshObstacle2D>();
        obstacle.Grid = grid;
        scene.Add(wall);
        obstacle.Refresh();
        agent.Update();
        Check(grid.GetPathSearchCount() == searches + 1 && agent.RemainingDistance > 8, "carved route");
        Check(agent.CalculatePath(destination, cells) == 10 && !grid.IsWalkable(5, 5), "obstacle query");
        wall.Transform.Position = grid.GetCellCenterWorld(5, 12);
        obstacle.Refresh();
        agent.Update();
        Check(grid.GetPathSearchCount() == searches + 3 && agent.RemainingDistance < 7.1f, "old bounds released");
        wall.Transform.Position = grid.GetCellCenterWorld(5, 5);
        obstacle.Shape = NavMeshObstacleShape2D.Circle;
        obstacle.Carving = false;
        obstacle.Radius = .4f;
        obstacle.Refresh();
        Check(agent.CalculatePath(destination, cells) == 8, "local avoidance leaves grid intact");
        for (int i = 0; i < 480 && agent.HasPath; i++)
        {
            time.Update(1f / 60);
            agent.Update();
            Check(Float3.Distance(agent.Transform.Position, wall.Transform.Position) >= .649f, "local obstacle crossed");
        }
        Check(!agent.HasPath && Float3.Distance(agent.Transform.Position, destination) < .01f,
            $"local steering stalled {agent.Transform.Position}");
        obstacle.Enabled = false;
        var other = Create(scene, grid, 2, 5);
        Check(other.SetDestination(destination) && agent.SetDestination(grid.GetCellCenterWorld(2, 5)), "head-on routes");
        for (int i = 0; i < 500 && (agent.HasPath || other.HasPath); i++)
        {
            time.Update(1f / 60);
            agent.Update();
            other.Update();
            Check(Float3.Distance(agent.Transform.Position, other.Transform.Position) >= .499f, "agents overlapped");
        }
        Check(!agent.HasPath && !other.HasPath, $"head-on stalled {agent.Transform.Position} {other.Transform.Position}");
        other.Enabled = false;
        agent.Enabled = false;
        obstacle.Carving = true;
        obstacle.Enabled = true;
        Check(grid.CalculatePath(start, end, cells) > 8, "re-enabled obstacle");
        obstacle.Enabled = false;
        Check(grid.CalculatePath(start, end, cells) == 8, "obstacle cleanup");
        Console.WriteLine("Clearance, local edits, obstacle lifetime and passing agents passed");
        Crowd(scene, 100);
        Crowd(scene, 500);
        Crowd(scene, 1000);
    }

    private static void Crowd(Scene scene, int count)
    {
        var layer = new GameObject("Crowd grid");
        var grid = layer.AddComponent<NavigationGrid2D>();
        grid.Size = new(180, 60);
        scene.Add(layer);
        var agents = new NavMeshAgent2D[count];
        for (int i = 0; i < count; i++)
        {
            int x = i / 50 * 2 + 3, y = i % 50 + 2;
            var agent = agents[i] = Create(scene, grid, x, y);
            Check(agent.SetDestination(grid.GetCellCenterWorld(x + 120, y)), "crowd route");
        }
        var time = Time.CurrentTime;
        void Tick()
        {
            time.Update(1f / 60);
            for (int i = 0; i < count; i++) agents[i].Update();
        }
        for (int i = 0; i < 120; i++) Tick();
        int gen0 = GC.CollectionCount(0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 240; i++) Tick();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        double mean = Stopwatch.GetElapsedTime(start).TotalMilliseconds / 240;
        Console.WriteLine($"{count} agents: {mean:F3} ms/tick, {allocated} B / 240 ticks, Gen0 {GC.CollectionCount(0) - gen0}");
        Check(allocated == 0, "crowd GC");
        for (int i = 0; i < count; i++)
            Check(agents[i].Velocity.X > 1.9f && agents[i].Transform.Position.X > i / 50 * 2 + 14, "advancing crowd");
        long searches = grid.GetPathSearchCount();
        grid.SetWalkable(90, 20, false);
        Tick();
        Check(grid.GetPathSearchCount() - searches == Math.Min(32, count / 50 * 5) && agents[^1].Velocity.X > 0, "bounded local replans");
        for (int i = 0; i < 5; i++) Tick();
        foreach (var agent in agents) Check(!agent.PathPending, "automatic replan starvation");
        if (count != 1000) return;

        // Keep invalidating the same routes and ensure later actors get a slot, even with a moving door.
        for (int i = 0; i < 100; i++)
        {
            var post = new GameObject("Post");
            post.Transform.Position = grid.GetCellCenterWorld(i, 58);
            post.AddComponent<NavMeshObstacle2D>().Grid = grid;
            scene.Add(post);
        }
        Check(!grid.IsWalkable(0, 58) && !grid.IsWalkable(99, 58) && grid.IsWalkable(100, 58), "obstacle bins");
        Tick();
        // A bulk edit can invalidate more routes than the journal retains.
        for (int i = 0; i < 34; i++) Tick();
        var wall = new GameObject("Busy doorway");
        var obstacle = wall.AddComponent<NavMeshObstacle2D>();
        obstacle.Grid = grid;
        wall.Transform.Position = grid.GetCellCenterWorld(87, 22);
        scene.Add(wall);
        var served = new bool[count];
        void MoveDoor(int tick)
        {
            wall.Transform.Position = grid.GetCellCenterWorld(87 + tick % 2, 22);
            obstacle.Refresh();
            long old = grid.GetPathSearchCount();
            Tick();
            long delta = grid.GetPathSearchCount() - old;
            Check(delta > 0 && delta <= 32, "per-grid automatic search budget");
            for (int i = 0; i < count; i++) served[i] |= !agents[i].PathPending;
        }
        for (int i = 0; i < 40; i++) MoveDoor(i);
        Array.Clear(served);
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 120; i++) MoveDoor(i);
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        mean = Stopwatch.GetElapsedTime(start).TotalMilliseconds / 120;
        Console.WriteLine($"1000 agents + 100 posts + moving door: {mean:F3} ms/tick, {allocated} B / 120 ticks");
        Check(allocated == 0 && Array.IndexOf(served, false) < 0, "moving door GC or starvation");
    }
}
