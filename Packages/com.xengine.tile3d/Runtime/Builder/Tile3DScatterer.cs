// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.Tile3D;

/// <summary>Rules for deterministic prop scattering across a <see cref="TileGrid2D"/>.</summary>
public struct TileScatterOptions
{
    public ScatterCellFilter Filter;
    public float Density;
    public float CellSize;
    public float SurfaceY;
    public float PositionJitter;
    public float MinScale;
    public float MaxScale;
    public int VariantCount;
    public int MinSpacingCells;

    public static TileScatterOptions Default => new()
    {
        Filter = ScatterCellFilter.InteriorOnly,
        Density = 0.2f,
        CellSize = 1f,
        SurfaceY = 1.25f,
        PositionJitter = 0.25f,
        MinScale = 0.85f,
        MaxScale = 1.2f,
        VariantCount = 1,
        MinSpacingCells = 1,
    };
}

/// <summary>
/// Deterministically generates world-space transform entries for props (trees, rocks, lamps)
/// matching a layer's occupancy rules.
/// </summary>
public static class Tile3DScatterer
{
    public static List<TilePlacementEntry> Generate(TileGrid2D grid, int seed, in TileScatterOptions options)
    {
        if (grid == null) throw new ArgumentNullException(nameof(grid));
        List<TilePlacementEntry> placements = new();
        if (options.Density <= 0f || grid.Width == 0 || grid.Height == 0) return placements;

        DeterministicRng rng = new(seed);
        int spacing = Math.Max(0, options.MinSpacingCells);
        int variants = Math.Max(1, options.VariantCount);
        float cell = MathF.Max(0.01f, options.CellSize);
        float jitter = Math.Clamp(options.PositionJitter, 0f, 0.49f) * cell;
        bool[] reserved = spacing > 0 ? new bool[grid.Width * grid.Height] : Array.Empty<bool>();

        for (int y = 0; y < grid.Height; y++)
        {
            for (int x = 0; x < grid.Width; x++)
            {
                if (!MatchesFilter(grid, x, y, options.Filter)) continue;
                if (spacing > 0 && IsNearReserved(reserved, grid.Width, grid.Height, x, y, spacing)) continue;
                if (!rng.NextBool(options.Density)) continue;

                if (spacing > 0) reserved[y * grid.Width + x] = true;

                float wx = (x + 0.5f) * cell + rng.NextRange(-jitter, jitter);
                float wz = (y + 0.5f) * cell + rng.NextRange(-jitter, jitter);
                float yaw = rng.NextRange(0f, 360f);
                float scale = rng.NextRange(options.MinScale, MathF.Max(options.MinScale, options.MaxScale));
                int variant = rng.NextInt(0, variants);

                placements.Add(new TilePlacementEntry(
                    TileShapeKind.Isolated,
                    x,
                    y,
                    new Float3(wx, options.SurfaceY, wz),
                    yaw,
                    scale,
                    variant));
            }
        }
        return placements;
    }

    private static bool MatchesFilter(TileGrid2D grid, int x, int y, ScatterCellFilter filter)
    {
        bool occupied = grid.Get(x, y);
        return filter switch
        {
            ScatterCellFilter.AnyOccupied => occupied,
            ScatterCellFilter.InteriorOnly => occupied && grid.CountNeighbors4(x, y) == 4,
            ScatterCellFilter.BoundaryOnly => occupied && grid.CountNeighbors4(x, y) < 4,
            ScatterCellFilter.EmptyOnly => !occupied,
            _ => false,
        };
    }

    private static bool IsNearReserved(bool[] reserved, int w, int h, int cx, int cy, int radius)
    {
        int x0 = Math.Max(0, cx - radius);
        int x1 = Math.Min(w - 1, cx + radius);
        int y0 = Math.Max(0, cy - radius);
        int y1 = Math.Min(h - 1, cy + radius);
        for (int y = y0; y <= y1; y++)
        {
            int row = y * w;
            for (int x = x0; x <= x1; x++)
                if (reserved[row + x]) return true;
        }
        return false;
    }
}
