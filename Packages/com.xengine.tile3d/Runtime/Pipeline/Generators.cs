// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Tile3D;

/// <summary>Produces a fresh <see cref="TileGrid2D"/> occupancy mask for a pipeline layer.</summary>
public interface ITileLayerGenerator
{
    string Name { get; }
    TileGrid2D Generate(int width, int height, int seed);
}

/// <summary>Random-seed cellular automata cave and island generator.</summary>
public sealed class CellularCaveGenerator : ITileLayerGenerator
{
    public string Name => "Cellular Cave";
    public float InitialFillProbability { get; set; } = 0.48f;
    public int Iterations { get; set; } = 4;
    public int BirthNeighbors { get; set; } = 5;
    public int SurviveNeighbors { get; set; } = 4;
    public bool SolidBorder { get; set; }

    public TileGrid2D Generate(int width, int height, int seed)
    {
        TileGrid2D current = new(width, height);
        TileGrid2D next = new(width, height);
        DeterministicRng rng = new(seed);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool edge = x == 0 || y == 0 || x == width - 1 || y == height - 1;
                if (SolidBorder && edge) current.Set(x, y, true);
                else current.Set(x, y, rng.NextBool(InitialFillProbability));
            }
        }

        int steps = Math.Max(0, Iterations);
        for (int iter = 0; iter < steps; iter++)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int neighbors = current.CountNeighbors8(x, y, outsideValue: SolidBorder);
                    bool alive = current.Get(x, y);
                    next.Set(x, y, alive ? neighbors >= SurviveNeighbors : neighbors >= BirthNeighbors);
                }
            }
            TileGrid2D swap = current;
            current = next;
            next = swap;
        }
        return current;
    }
}

/// <summary>Fractional Brownian motion (FBM) value-noise island/continent mask generator.</summary>
public sealed class FbmHeightMaskGenerator : ITileLayerGenerator
{
    public string Name => "FBM Height Mask";
    public float Frequency { get; set; } = 0.08f;
    public int Octaves { get; set; } = 4;
    public float Persistence { get; set; } = 0.5f;
    public float Threshold { get; set; } = 0.34f;
    public bool RadialIslandFalloff { get; set; } = true;
    public float FalloffStrength { get; set; } = 0.45f;

    public TileGrid2D Generate(int width, int height, int seed)
    {
        TileGrid2D grid = new(width, height);
        if (width == 0 || height == 0) return grid;

        int octaves = Math.Clamp(Octaves, 1, 8);
        float invHalfW = width > 1 ? 2f / (width - 1) : 1f;
        float invHalfH = height > 1 ? 2f / (height - 1) : 1f;

        for (int y = 0; y < height; y++)
        {
            float ny = y * invHalfH - 1f;
            for (int x = 0; x < width; x++)
            {
                float nx = x * invHalfW - 1f;
                float value = SampleFbm(x * Frequency, y * Frequency, seed, octaves, Persistence);
                if (RadialIslandFalloff)
                {
                    float dist = MathF.Sqrt(nx * nx + ny * ny);
                    value -= MathF.Max(0f, dist - 0.15f) * FalloffStrength;
                }
                grid.Set(x, y, value >= Threshold);
            }
        }
        return grid;
    }

    private static float SampleFbm(float x, float y, int seed, int octaves, float persistence)
    {
        float sum = 0f;
        float amp = 1f;
        float norm = 0f;
        float freq = 1f;
        for (int o = 0; o < octaves; o++)
        {
            sum += SampleValueNoise(x * freq, y * freq, seed + o * 7919) * amp;
            norm += amp;
            amp *= persistence;
            freq *= 2f;
        }
        return norm > 0f ? sum / norm : 0f;
    }

    private static float SampleValueNoise(float x, float y, int seed)
    {
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        float tx = x - x0;
        float ty = y - y0;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);

        float v00 = DeterministicRng.HashFloat2D(seed, x0, y0);
        float v10 = DeterministicRng.HashFloat2D(seed, x0 + 1, y0);
        float v01 = DeterministicRng.HashFloat2D(seed, x0, y0 + 1);
        float v11 = DeterministicRng.HashFloat2D(seed, x0 + 1, y0 + 1);
        float ix0 = v00 + (v10 - v00) * tx;
        float ix1 = v01 + (v11 - v01) * tx;
        return ix0 + (ix1 - ix0) * ty;
    }
}

/// <summary>Geometric shape kinds for <see cref="ShapeStampGenerator"/>.</summary>
public enum StampShape
{
    Rectangle,
    Ellipse,
    CrossCorridor,
}

/// <summary>Stamps deterministic geometric shapes onto the grid.</summary>
public sealed class ShapeStampGenerator : ITileLayerGenerator
{
    public string Name => "Shape Stamp";
    public StampShape Shape { get; set; } = StampShape.Ellipse;
    public float CenterX { get; set; } = 0.5f;
    public float CenterY { get; set; } = 0.5f;
    public float RadiusX { get; set; } = 0.35f;
    public float RadiusY { get; set; } = 0.35f;
    public float CorridorHalfWidth { get; set; } = 0.1f;

    public TileGrid2D Generate(int width, int height, int seed)
    {
        TileGrid2D grid = new(width, height);
        if (width == 0 || height == 0) return grid;

        float cx = CenterX * (width - 1);
        float cy = CenterY * (height - 1);
        float rx = MathF.Max(0.5f, RadiusX * width);
        float ry = MathF.Max(0.5f, RadiusY * height);
        float cw = MathF.Max(0.5f, CorridorHalfWidth * Math.Min(width, height));

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float dx = x - cx;
                float dy = y - cy;
                bool inside = Shape switch
                {
                    StampShape.Rectangle => MathF.Abs(dx) <= rx && MathF.Abs(dy) <= ry,
                    StampShape.Ellipse => (dx * dx) / (rx * rx) + (dy * dy) / (ry * ry) <= 1f,
                    StampShape.CrossCorridor => (MathF.Abs(dx) <= cw && MathF.Abs(dy) <= ry) || (MathF.Abs(dy) <= cw && MathF.Abs(dx) <= rx),
                    _ => false,
                };
                grid.Set(x, y, inside);
            }
        }
        return grid;
    }
}

/// <summary>Deterministic random-walk corridor/path generator.</summary>
public sealed class TunnelWalkGenerator : ITileLayerGenerator
{
    public string Name => "Tunnel Walk";
    public int Walkers { get; set; } = 3;
    public int StepsPerWalker { get; set; } = 120;
    public int BrushRadius { get; set; } = 1;

    public TileGrid2D Generate(int width, int height, int seed)
    {
        TileGrid2D grid = new(width, height);
        if (width == 0 || height == 0) return grid;

        DeterministicRng rng = new(seed);
        int walkers = Math.Max(1, Walkers);
        int steps = Math.Max(1, StepsPerWalker);
        int radius = Math.Max(0, BrushRadius);

        for (int w = 0; w < walkers; w++)
        {
            int x = width / 2;
            int y = height / 2;
            for (int s = 0; s < steps; s++)
            {
                StampBrush(grid, x, y, radius);
                int dir = rng.NextInt(0, 4);
                if (dir == 0) y++;
                else if (dir == 1) x++;
                else if (dir == 2) y--;
                else x--;
                x = Math.Clamp(x, radius, Math.Max(radius, width - 1 - radius));
                y = Math.Clamp(y, radius, Math.Max(radius, height - 1 - radius));
            }
        }
        return grid;
    }

    private static void StampBrush(TileGrid2D grid, int cx, int cy, int r)
    {
        for (int dy = -r; dy <= r; dy++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                grid.Set(cx + dx, cy + dy, true);
            }
        }
    }
}
