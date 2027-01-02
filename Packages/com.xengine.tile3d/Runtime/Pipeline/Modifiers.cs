// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.Tile3D;

/// <summary>Transforms a layer's occupancy grid in place.</summary>
public interface ITileLayerModifier
{
    string Name { get; }
    void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers);
}

/// <summary>Inverts every cell in the grid.</summary>
public sealed class InvertModifier : ITileLayerModifier
{
    public string Name => "Invert";

    public void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers)
    {
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
                grid.Set(x, y, !grid.Get(x, y));
    }
}

/// <summary>Smooths jagged edges using an 8-neighbor majority filter.</summary>
public sealed class SmoothModifier : ITileLayerModifier
{
    public string Name => "Smooth";
    public int Iterations { get; set; } = 1;
    public int FillThreshold { get; set; } = 5;
    public int ClearThreshold { get; set; } = 3;

    public void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers)
    {
        int steps = Math.Max(0, Iterations);
        if (steps == 0) return;
        TileGrid2D snapshot = new(grid.Width, grid.Height);
        for (int i = 0; i < steps; i++)
        {
            snapshot.CopyFrom(grid);
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    int n = snapshot.CountNeighbors8(x, y);
                    if (n >= FillThreshold) grid.Set(x, y, true);
                    else if (n <= ClearThreshold) grid.Set(x, y, false);
                }
            }
        }
    }
}

/// <summary>Expands (dilate) or shrinks (erode) occupied regions by a Manhattan/square radius.</summary>
public sealed class MorphologyModifier : ITileLayerModifier
{
    public string Name => Operation == MorphologyOperation.Dilate ? "Dilate" : "Erode";
    public MorphologyOperation Operation { get; set; } = MorphologyOperation.Erode;
    public int Radius { get; set; } = 1;

    public void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers)
    {
        int r = Math.Max(1, Radius);
        TileGrid2D snapshot = grid.Clone();
        bool dilate = Operation == MorphologyOperation.Dilate;

        for (int y = 0; y < grid.Height; y++)
        {
            for (int x = 0; x < grid.Width; x++)
            {
                bool match = !dilate;
                for (int dy = -r; dy <= r; dy++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        bool sample = snapshot.Get(x + dx, y + dy, defaultValue: !dilate);
                        if (dilate && sample) { match = true; goto Done; }
                        if (!dilate && !sample) { match = false; goto Done; }
                    }
                }
            Done:
                grid.Set(x, y, match);
            }
        }
    }
}

/// <summary>Forces an outer border margin of the grid to solid or empty.</summary>
public sealed class BorderFrameModifier : ITileLayerModifier
{
    public string Name => "Border Frame";
    public int Thickness { get; set; } = 1;
    public bool Solid { get; set; }

    public void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers)
    {
        int t = Math.Max(0, Thickness);
        if (t == 0) return;
        for (int y = 0; y < grid.Height; y++)
        {
            for (int x = 0; x < grid.Width; x++)
            {
                if (x < t || y < t || x >= grid.Width - t || y >= grid.Height - t)
                    grid.Set(x, y, Solid);
            }
        }
    }
}

/// <summary>Combines the active grid with another previously evaluated named layer.</summary>
public sealed class CombineLayerModifier : ITileLayerModifier
{
    public string Name => $"Combine ({Mode})";
    public string SourceLayerName { get; set; } = string.Empty;
    public GridMergeMode Mode { get; set; } = GridMergeMode.Union;

    public void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers)
    {
        if (string.IsNullOrEmpty(SourceLayerName) || !layers.TryGetValue(SourceLayerName, out TileGrid2D? other))
            return;
        grid.CombineWith(other, Mode);
    }
}

/// <summary>
/// Filters 4-connected occupied regions by minimum cell count, or keeps only the single largest region.
/// </summary>
public sealed class IslandFilterModifier : ITileLayerModifier
{
    public string Name => "Island Filter";
    public int MinCells { get; set; } = 6;
    public bool KeepLargestOnly { get; set; }

    public void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers)
    {
        int w = grid.Width;
        int h = grid.Height;
        int[] labels = new int[w * h];
        List<int> sizes = new() { 0 };
        Queue<(int X, int Y)> queue = new();

        int currentLabel = 0;
        int largestLabel = 0;
        int largestSize = 0;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (!grid.Get(x, y) || labels[idx] != 0) continue;

                currentLabel++;
                int count = 0;
                labels[idx] = currentLabel;
                queue.Enqueue((x, y));

                while (queue.Count > 0)
                {
                    (int cx, int cy) = queue.Dequeue();
                    count++;
                    TryVisit(grid, labels, queue, cx, cy + 1, currentLabel);
                    TryVisit(grid, labels, queue, cx + 1, cy, currentLabel);
                    TryVisit(grid, labels, queue, cx, cy - 1, currentLabel);
                    TryVisit(grid, labels, queue, cx - 1, cy, currentLabel);
                }

                sizes.Add(count);
                if (count > largestSize)
                {
                    largestSize = count;
                    largestLabel = currentLabel;
                }
            }
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int lbl = labels[y * w + x];
                if (lbl == 0) continue;
                bool keep = KeepLargestOnly ? lbl == largestLabel : sizes[lbl] >= MinCells;
                if (!keep) grid.Set(x, y, false);
            }
        }
    }

    private static void TryVisit(TileGrid2D grid, int[] labels, Queue<(int X, int Y)> queue, int x, int y, int label)
    {
        if (!grid.InBounds(x, y) || !grid.Get(x, y)) return;
        int idx = y * grid.Width + x;
        if (labels[idx] != 0) return;
        labels[idx] = label;
        queue.Enqueue((x, y));
    }
}

/// <summary>Retains only occupied cells adjacent to at least one empty cell (ideal for cliffs/walls).</summary>
public sealed class OutlineModifier : ITileLayerModifier
{
    public string Name => "Outline";
    public bool DiagonalNeighbors { get; set; }

    public void Apply(TileGrid2D grid, int seed, IReadOnlyDictionary<string, TileGrid2D> layers)
    {
        TileGrid2D snapshot = grid.Clone();
        for (int y = 0; y < grid.Height; y++)
        {
            for (int x = 0; x < grid.Width; x++)
            {
                if (!snapshot.Get(x, y)) continue;
                bool interior = DiagonalNeighbors
                    ? snapshot.CountNeighbors8(x, y) == 8
                    : snapshot.CountNeighbors4(x, y) == 4;
                if (interior) grid.Set(x, y, false);
            }
        }
    }
}
