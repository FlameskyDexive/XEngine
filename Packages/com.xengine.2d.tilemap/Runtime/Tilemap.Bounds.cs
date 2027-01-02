// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

public sealed partial class Tilemap
{
    [NonSerialized] private object? _boundsCells;
    [NonSerialized] private uint _boundsVersion;
    [NonSerialized] private Float3 _boundsCellSize;
    [NonSerialized] private GridLayout _boundsLayout;
    [NonSerialized] private Float4x4 _boundsMatrix;
    [NonSerialized] private Float2 _boundsMin, _boundsMax;

    /// <summary>World rectangle covering occupied grid cells. Tall sprites and prefab visuals
    /// do not change the playable area. Rebuild only on a grid or transform change.</summary>
    public override bool TryGetWorldBounds(out Float2 min, out Float2 max)
    {
        min = max = default;
        if (cells.Count == 0) return false;

        Grid? grid = LayoutGrid;
        var size = grid?.CellSize ?? new Float3(1, 1, 0);
        var layout = grid?.Layout ?? GridLayout.Rectangle;
        uint version = GridVersion;
        var matrix = Transform.LocalToWorldMatrix;
        if (!ReferenceEquals(_boundsCells, cells) || _boundsVersion != version ||
            _boundsLayout != layout || _boundsCellSize != size || !_boundsMatrix.Equals(matrix))
        {
            _boundsCells = cells;
            _boundsVersion = version;
            _boundsLayout = layout;
            _boundsCellSize = size;
            _boundsMatrix = matrix;
            _boundsMin = new(float.PositiveInfinity, float.PositiveInfinity);
            _boundsMax = new(float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                IncludeCorner(c.X, c.Y);
                IncludeCorner(c.X + 1, c.Y);
                IncludeCorner(c.X, c.Y + 1);
                IncludeCorner(c.X + 1, c.Y + 1);
            }
        }
        min = _boundsMin;
        max = _boundsMax;
        return true;

        void IncludeCorner(int x, int y)
        {
            Float3 p = Float4x4.TransformPoint(grid?.CellToLocal(x, y) ?? new Float3(x, y, 0), matrix);
            _boundsMin = new(MathF.Min(_boundsMin.X, p.X), MathF.Min(_boundsMin.Y, p.Y));
            _boundsMax = new(MathF.Max(_boundsMax.X, p.X), MathF.Max(_boundsMax.Y, p.Y));
        }
    }
}
