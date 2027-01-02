// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>
/// Paints a tile onto a <see cref="Tilemap"/> as a rectangle of cell indices or an axial hex disk.
/// Grid layout only changes world pose; fill happens in cell space.
/// </summary>
public sealed class GridBrush
{
    public TileBase? Tile;

    public void Paint(Tilemap map, int x, int y)
    {
        map?.SetTile(x, y, Tile);
    }

    /// <summary>Resolve the brush value once for the entire rectangle.</summary>
    public void FillRect(Tilemap map, int x0, int y0, int x1, int y1)
        => map?.FillRect(x0, y0, x1, y1, map.GetTileValue(Tile));

    /// <summary>Fill the axial hex disk, visiting only cells inside its boundary.</summary>
    public void FillHex(Tilemap map, int cx, int cy, int radius)
    {
        if (map is null) return;
        int value = map.GetTileValue(Tile);
        radius = Math.Max(0, radius);
        for (int q = -radius; q <= radius; q++)
        {
            int start = Math.Max(-radius, -radius - q);
            int end = Math.Min(radius, radius - q);
            for (int r = start; r <= end; r++)
                map.SetCell(cx + q, cy + r, value);
        }
    }
}
