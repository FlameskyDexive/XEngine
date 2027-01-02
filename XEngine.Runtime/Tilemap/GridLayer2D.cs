// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Finite set of cells supplied by a scene layer or a procedural data source.</summary>
public interface IGridData2D
{
    /// <summary>Entry cost. Return zero for blocked cells and cells outside the grid.</summary>
    float GetMoveCost(int x, int y);

    /// <summary>Lower bound for walkable cells. Zero is safe if the minimum is unknown.</summary>
    float MinimumMoveCost => 0;
}

/// <summary>A bounded or sparse source of cells in a Grid's coordinate system.</summary>
public abstract class GridLayer2D : MonoBehaviour, IGridData2D
{
    [NonSerialized] private readonly List<Grid> _grids = new(1);

    /// <summary>Grid controlling cell geometry, or null for the default unit grid.</summary>
    public Grid? LayoutGrid
    {
        get
        {
            for (GameObject? parent = GameObject; parent is not null; parent = parent.Parent)
            {
                parent.GetComponents(_grids);
                if (_grids.Count != 0) return _grids[0];
            }
            return null;
        }
    }

    /// <summary>Center of a rendered cell in layer-local coordinates.</summary>
    public Float3 GetCellCenterLocal(int x, int y)
    {
        var grid = LayoutGrid;
        return grid == null ? new Float3(x + .5f, y + .5f, 0)
            : grid.CellToLocal(x, y) + grid.CellToLocal(1, 1) * .5f;
    }

    /// <summary>World-space center used for prefab placement and 2D navigation.</summary>
    public Float3 GetCellCenterWorld(int x, int y) => Transform.TransformPoint(GetCellCenterLocal(x, y));

    /// <summary>Cell containing a world-space point on this layer.</summary>
    public Int2 WorldToCell(Float3 position)
    {
        var local = Transform.InverseTransformPoint(position);
        if (LayoutGrid is not { } grid) return new((int)MathF.Floor(local.X), (int)MathF.Floor(local.Y));
        grid.LocalToCell(local, out int x, out int y);
        return new(x, y);
    }

    /// <summary>Axis-aligned world bounds of occupied cell footprints, when available.</summary>
    public virtual bool TryGetWorldBounds(out Float2 min, out Float2 max)
    {
        min = max = default;
        return false;
    }

    /// <summary>Entry cost. Return zero for blocked cells and cells outside the layer.</summary>
    public abstract float GetMoveCost(int x, int y);

    /// <summary>Lower bound for a traversable cell. Zero is safe for custom grids with unknown costs.</summary>
    public virtual float MinimumMoveCost => 0;

    [NonSerialized] private uint _revision;

    /// <summary>Changes when the grid's contents or entry costs change.</summary>
    public virtual uint GridVersion => _revision;

    /// <summary>Notify consumers after editing cell data or traversal settings.</summary>
    protected void MarkGridChanged()
    {
        _revision++;
        _retained = 0;
    }

    // Only allocate the journal on the first localized edit. A full edit or journal
    // overflow invalidates older routes, including routes spanning revision wraparound.
    private const int HistorySize = 64;
    [NonSerialized] private (Int2 Min, Int2 Max)[]? _history;
    [NonSerialized] private int _retained;

    /// <summary>Invalidate traversal data for an inclusive cell rectangle, e.g. a moving obstacle.</summary>
    public void NotifyNavigationChanged(Int2 min, Int2 max)
    {
        _history ??= new (Int2, Int2)[HistorySize];
        _history[_revision++ % HistorySize] = (min, max);
        if (_retained < HistorySize) _retained++;
    }

    /// <summary>True if edits might affect this route. Unknown or expired history is conservative.</summary>
    public bool HasGridChangesSince(uint previous, Int2 min, Int2 max)
    {
        uint version = GridVersion;
        if (version == previous) return false;
        if (version != _revision || unchecked(version - previous) > _retained) return true;
        while (previous != version)
        {
            var edit = _history![previous++ % HistorySize];
            if (edit.Min.X <= max.X && edit.Max.X >= min.X && edit.Min.Y <= max.Y && edit.Max.Y >= min.Y)
                return true;
        }
        return false;
    }
}
