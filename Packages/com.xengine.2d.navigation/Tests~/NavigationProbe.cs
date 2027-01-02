// Compiled with 2D Navigation alone, without a reference to Tilemap.
using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Vector;

[ExecuteAlways]
public sealed class NavigationProbe : MonoBehaviour
{
    public string Result = "";

    private sealed class ArrayGrid : IGridData2D
    {
        private readonly float[,] _data = { { 1, 5, 1 }, { .25f, .25f, .25f } };
        public float GetMoveCost(int x, int y) => (uint)x < 3 && (uint)y < 2 ? _data[y, x] : 0;
    }

    public override void OnEnable()
    {
        var map = XEngine.Runtime.Resources.Scene.Current!.FindObjectsOfType<NavigationGrid2D>()[0]!;
        var agent = GetComponent<NavMeshAgent2D>()!;
        var path = new List<Int2>();
        if (Result is "created" or "reopened")
        {
            Result = ReferenceEquals(agent.Grid, map) && map.GetMoveCost(0, 0) == 0 && map.GetMoveCost(1, 1) == .5f
                ? "reopened" : "lost overrides or grid reference";
            return;
        }

        if (!new ArrayGrid().CalculatePath(Int2.Zero, new(2, 0), path) || path.Count != 5)
            throw new Exception("Custom grid failed");

        map.Origin = new(-2, 0);
        map.Size = new(5, 2);
        map.SetWalkable(0, 0, false);
        map.SetMoveCost(1, 1, .5f);
        map.SetWalkable(0, 1, false);
        var start = new Int2(-2, 0);
        var end = new Int2(2, 0);
        if (map.CalculatePath(start, end, path, true) || path.Count != 0 || map.IsWalkable(3, 0))
            throw new Exception("Wall or bounds failed");
        map.SetWalkable(0, 1, true);
        if (!map.CalculatePath(start, end, path) || path.Count != 7 || path.Contains(Int2.Zero))
            throw new Exception("Door did not open");

        Span<Int2> cells = stackalloc Int2[8];
        if (map.CalculatePath(start, end, cells) != 7 || cells[0] != start || cells[6] != end)
            throw new Exception("Span path failed");
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            if (!map.CalculatePath(start, end, path) || map.CalculatePath(start, end, cells) != 7) throw new Exception("Repeat failed");
        if (before != GC.GetAllocatedBytesForCurrentThread()) throw new Exception("Path allocations");

        agent.Grid = map;
        Transform.Position = map.GetCellCenterWorld(-2, 0);
        if (!agent.SetDestination(map.GetCellCenterWorld(2, 0))) throw new Exception("Agent failed");
        map.SetWalkable(0, 1, false);
        agent.Update();
        if (agent.HasPath) throw new Exception("Stale route");
        map.SetWalkable(0, 1, true);
        agent.Update();
        if (!agent.HasPath) throw new Exception("Repath failed");
        agent.ResetPath();
        Result = "created";
    }
}
