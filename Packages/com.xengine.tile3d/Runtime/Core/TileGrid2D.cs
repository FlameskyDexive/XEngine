// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Tile3D;

/// <summary>
/// Compact row-major 2D boolean occupancy grid used throughout the Tile3D pipeline.
/// Out-of-bounds queries return <paramref name="defaultValue"/> (false by default).
/// </summary>
public sealed class TileGrid2D
{
    private readonly byte[] _cells;

    public int Width { get; }
    public int Height { get; }
    public int CellCount => _cells.Length;

    public TileGrid2D(int width, int height)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        Width = width;
        Height = height;
        _cells = new byte[width * height];
    }

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    public bool Get(int x, int y, bool defaultValue = false) =>
        InBounds(x, y) ? _cells[y * Width + x] != 0 : defaultValue;

    public void Set(int x, int y, bool occupied)
    {
        if (!InBounds(x, y)) return;
        _cells[y * Width + x] = occupied ? (byte)1 : (byte)0;
    }

    public void Clear() => Array.Clear(_cells, 0, _cells.Length);

    public void Fill(bool occupied) => Array.Fill(_cells, occupied ? (byte)1 : (byte)0);

    public TileGrid2D Clone()
    {
        TileGrid2D copy = new(Width, Height);
        Buffer.BlockCopy(_cells, 0, copy._cells, 0, _cells.Length);
        return copy;
    }

    public void CopyFrom(TileGrid2D source)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (source.Width != Width || source.Height != Height)
            throw new ArgumentException("Source grid dimensions must match destination grid dimensions.", nameof(source));
        Buffer.BlockCopy(source._cells, 0, _cells, 0, _cells.Length);
    }

    public int CountOccupied()
    {
        int total = 0;
        for (int i = 0; i < _cells.Length; i++) total += _cells[i];
        return total;
    }

    public int CountNeighbors4(int x, int y, bool outsideValue = false)
    {
        int count = 0;
        if (Get(x, y + 1, outsideValue)) count++;
        if (Get(x + 1, y, outsideValue)) count++;
        if (Get(x, y - 1, outsideValue)) count++;
        if (Get(x - 1, y, outsideValue)) count++;
        return count;
    }

    public int CountNeighbors8(int x, int y, bool outsideValue = false)
    {
        int count = 0;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                if (Get(x + dx, y + dy, outsideValue)) count++;
            }
        }
        return count;
    }

    /// <summary>Cardinal neighbor bitmask: North (+Y) = 1, East (+X) = 2, South (-Y) = 4, West (-X) = 8.</summary>
    public int ComputeCardinalMask(int x, int y, bool outsideValue = false)
    {
        int mask = 0;
        if (Get(x, y + 1, outsideValue)) mask |= 1;
        if (Get(x + 1, y, outsideValue)) mask |= 2;
        if (Get(x, y - 1, outsideValue)) mask |= 4;
        if (Get(x - 1, y, outsideValue)) mask |= 8;
        return mask;
    }

    /// <summary>
    /// Dual-grid corner bitmask for vertex (<paramref name="vx"/>, <paramref name="vy"/>)
    /// spanning cells (vx-1, vy-1), (vx, vy-1), (vx-1, vy), (vx, vy):
    /// SW = 1, SE = 2, NW = 4, NE = 8.
    /// </summary>
    public int ComputeDualCornerMask(int vx, int vy, bool outsideValue = false)
    {
        int mask = 0;
        if (Get(vx - 1, vy - 1, outsideValue)) mask |= 1;
        if (Get(vx, vy - 1, outsideValue)) mask |= 2;
        if (Get(vx - 1, vy, outsideValue)) mask |= 4;
        if (Get(vx, vy, outsideValue)) mask |= 8;
        return mask;
    }

    public void CombineWith(TileGrid2D other, GridMergeMode mode)
    {
        if (other == null) throw new ArgumentNullException(nameof(other));
        int w = Math.Min(Width, other.Width);
        int h = Math.Min(Height, other.Height);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool a = Get(x, y);
                bool b = other.Get(x, y);
                bool r = mode switch
                {
                    GridMergeMode.Union => a || b,
                    GridMergeMode.Intersect => a && b,
                    GridMergeMode.Subtract => a && !b,
                    GridMergeMode.Xor => a ^ b,
                    _ => a,
                };
                Set(x, y, r);
            }
        }
    }
}
