// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Weighted A* for finite grids. The source can be a scene layer or ordinary game data.</summary>
public static class GridNavigation2D
{
    private static readonly ConditionalWeakTable<IGridData2D, PathSearch> Searches = new();

    /// <summary>Actual A* searches on this map, including queries and automatic replanning.</summary>
    public static long GetPathSearchCount(this IGridData2D map) =>
        Searches.TryGetValue(map, out var search) ? search.Count : 0;

    /// <summary>Check static traversal and carved obstacles for a point agent.</summary>
    public static bool IsWalkable(this IGridData2D map, int x, int y) => IsWalkable(map, x, y, 0);

    /// <summary>Test a disk at the cell center. Radius is in world units, or cell units for custom data.</summary>
    public static bool IsWalkable(this IGridData2D map, int x, int y, float radius) =>
        new NavigationQuery2D(map, radius).Walkable(new(x, y));

    internal static bool HasCost(this IGridData2D map, int x, int y)
    {
        float cost = map.GetMoveCost(x, y);
        return cost > 0 && float.IsFinite(cost);
    }

    /// <summary>
    /// Find a minimum-cost path including both endpoints. Clears the caller's list on failure.
    /// Diagonals cost √2 times the entry cost and require both adjacent cells to be walkable.
    /// Hexagon layers always have six equal-length axial neighbors, independent of allowDiagonal.
    /// </summary>
    public static bool CalculatePath(this IGridData2D map, Int2 start, Int2 destination, List<Int2> path, bool allowDiagonal = false)
        => CalculatePath(map, start, destination, path, 0, allowDiagonal);

    /// <summary>Calculate a route with world-space radius and dynamic obstacle clearance.</summary>
    public static bool CalculatePath(this IGridData2D map, Int2 start, Int2 destination, List<Int2> path, float radius, bool allowDiagonal = false)
        => CalculatePath(map, start, destination, path, allowDiagonal, null, radius);

    internal static bool CalculatePath(IGridData2D map, Int2 start, Int2 destination, List<Int2> path,
        bool allowDiagonal, HashSet<Int2>? avoid, float radius)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(path);
        path.Clear();
        var query = new NavigationQuery2D(map, radius);
        if (!query.Walkable(start) || !query.Walkable(destination))
            return false;
        if (start == destination) { path.Add(start); return true; }
        return Searches.GetValue(map, static _ => new PathSearch()).Find(map, start, destination, path, default, allowDiagonal, avoid, in query) > 0;
    }

    /// <summary>
    /// Writes the complete route including endpoints. Zero means unreachable. A negative return
    /// value gives the required capacity, negated, and leaves the buffer untouched.
    /// </summary>
    public static int CalculatePath(this IGridData2D map, Int2 start, Int2 destination, Span<Int2> path, bool allowDiagonal = false)
        => CalculatePath(map, start, destination, path, 0, allowDiagonal);

    /// <summary>Write a radius-aware path or return negative required capacity without touching the buffer.</summary>
    public static int CalculatePath(this IGridData2D map, Int2 start, Int2 destination, Span<Int2> path, float radius, bool allowDiagonal = false)
    {
        ArgumentNullException.ThrowIfNull(map);
        var query = new NavigationQuery2D(map, radius);
        if (!query.Walkable(start) || !query.Walkable(destination)) return 0;
        if (start == destination)
        {
            if (path.IsEmpty) return -1;
            path[0] = start;
            return 1;
        }
        return Searches.GetValue(map, static _ => new PathSearch()).Find(map, start, destination, null, path, allowDiagonal, null, in query);
    }

    private sealed class PathSearch
    {
        private const double Diagonal = 1.4142135623730951;
        private static readonly Int2[] Directions =
        [
            new(1, 0), new(0, 1), new(-1, 0), new(0, -1),
            new(1, 1), new(-1, 1), new(-1, -1), new(1, -1)
        ];
        // Grid.CellToLocal projects (q,r) to (q + r/2, r). The third axis is s = -q-r.
        private static readonly Int2[] HexDirections =
        [
            new(1, 0), new(0, 1), new(-1, 0), new(0, -1), new(1, -1), new(-1, 1)
        ];

        internal long Count;
        private readonly Dictionary<(int X, int Y), (Int2 Parent, double Cost)> _visited = [];
        private readonly PriorityQueue<(Int2 Cell, double Cost), (double Estimate, double Remaining)> _open = new();

        internal int Find(IGridData2D map, Int2 start, Int2 end, List<Int2>? path, Span<Int2> buffer,
            bool diagonal, HashSet<Int2>? avoid, in NavigationQuery2D query)
        {
            Count++;
            bool hex = map is GridLayer2D layer && layer.LayoutGrid?.Layout == GridLayout.Hexagon;
            var directions = hex ? HexDirections : Directions;
            int neighbors = hex ? 6 : diagonal ? 8 : 4;
            _visited.Clear();
            _open.Clear();
            _visited.Add((start.X, start.Y), (start, 0));
            _open.Enqueue((start, 0), default);
            double minimum = map.MinimumMoveCost;
            if (!double.IsFinite(minimum) || minimum < 0) minimum = 0;
            while (_open.TryDequeue(out var current, out _))
            {
                Int2 cell = current.Cell;
                if (current.Cost > _visited[(cell.X, cell.Y)].Cost) continue;
                if (cell == end)
                {
                    if (path == null)
                    {
                        int count = 1;
                        for (var p = end; p != start; p = _visited[(p.X, p.Y)].Parent) count++;
                        if (count > buffer.Length) return -count;
                        for (int index = count - 1; index >= 0; index--)
                        {
                            buffer[index] = cell;
                            cell = _visited[(cell.X, cell.Y)].Parent;
                        }
                        return count;
                    }
                    while (cell != start)
                    {
                        path.Add(cell);
                        cell = _visited[(cell.X, cell.Y)].Parent;
                    }
                    path.Add(start);
                    path.Reverse();
                    return path.Count;
                }

                for (int i = 0; i < neighbors; i++)
                {
                    Int2 next = cell + directions[i];
                    bool corner = !hex && i >= 4;
                    // Do not connect opposite ends of the signed coordinate range.
                    if (Math.Abs((long)next.X - cell.X) > 1 || Math.Abs((long)next.Y - cell.Y) > 1) continue;
                    if (avoid != null && (avoid.Contains(next) || (corner &&
                        (avoid.Contains(new Int2(cell.X, next.Y)) || avoid.Contains(new Int2(next.X, cell.Y)))))) continue;
                    float cost = map.GetMoveCost(next.X, next.Y);
                    if (cost <= 0 || !float.IsFinite(cost)) continue;
                    if (corner && (!query.Walkable(new(cell.X, next.Y)) ||
                                   !query.Walkable(new(next.X, cell.Y)))) continue;
                    double distance = current.Cost + cost * (corner ? Diagonal : 1);
                    if (_visited.TryGetValue((next.X, next.Y), out var previous) && previous.Cost <= distance) continue;
                    if (!query.Clear(cell, next)) continue;
                    _visited[(next.X, next.Y)] = (cell, distance);
                    // Cube distance on hexes, otherwise Manhattan / octile distance.
                    double q = (double)end.X - next.X, r = (double)end.Y - next.Y;
                    double dx = Math.Abs(q), dy = Math.Abs(r);
                    double remaining = minimum * (hex ? (dx + dy + Math.Abs(q + r)) * .5
                        : dx + dy + (diagonal ? (Diagonal - 2) * Math.Min(dx, dy) : 0));
                    _open.Enqueue((next, distance), (distance + remaining, remaining));
                }
            }
            return 0;
        }
    }
}
