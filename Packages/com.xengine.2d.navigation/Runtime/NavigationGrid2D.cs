// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Rectangular walkable area with sparse overrides. Works with or without a parent Grid.</summary>
[AddComponentMenu("AI/Navigation Grid 2D")]
[Preserve]
public sealed class NavigationGrid2D : GridLayer2D
{
    /// <summary>First cell in the walkable area, inclusive.</summary>
    public Int2 Origin;
    /// <summary>Width and height of the walkable area in cells.</summary>
    public Int2 Size = new(32, 32);

    [Serializable]
    private struct Entry
    {
        public Int2 Cell;
        public float Cost;
    }

    [SerializeField, HideInInspector] private List<Entry> overrides = [];
    [NonSerialized] private Dictionary<Int2, int>? _index;
    [NonSerialized] private float _minimum = 1;
    [NonSerialized] private Int2 _origin, _size;

    /// <inheritdoc/>
    public override uint GridVersion
    {
        get
        {
            if (_origin != Origin || _size != Size)
            {
                _origin = Origin;
                _size = Size;
                MarkGridChanged();
            }
            return base.GridVersion;
        }
    }

    private void EnsureIndex()
    {
        if (_index != null) return;
        _index = new(overrides.Count);
        _minimum = 1;
        for (int i = 0; i < overrides.Count; i++)
        {
            var entry = overrides[i];
            _index[entry.Cell] = i;
            if (entry.Cost > 0) _minimum = Math.Min(_minimum, entry.Cost);
        }
    }

    /// <inheritdoc/>
    public override float MinimumMoveCost
    {
        get { EnsureIndex(); return _minimum; }
    }

    /// <inheritdoc/>
    public override float GetMoveCost(int x, int y)
    {
        if (x < Origin.X || y < Origin.Y || (long)x - Origin.X >= Size.X || (long)y - Origin.Y >= Size.Y)
            return 0;
        if (overrides.Count == 0) return 1;
        EnsureIndex();
        return _index!.TryGetValue(new(x, y), out int i) ? overrides[i].Cost : 1;
    }

    /// <summary>Change a cell's cost. Zero blocks the cell and one removes the override.</summary>
    public void SetMoveCost(int x, int y, float cost)
    {
        if (!float.IsFinite(cost) || cost < 0) throw new ArgumentOutOfRangeException(nameof(cost));
        EnsureIndex();
        var cell = new Int2(x, y);
        bool found = _index!.TryGetValue(cell, out int i);
        float previous = found ? overrides[i].Cost : 1;
        if (previous == cost) return;
        if (cost == 1)
        {
            var last = overrides[^1];
            overrides[i] = last;
            _index[last.Cell] = i;
            overrides.RemoveAt(overrides.Count - 1);
            _index.Remove(cell);
        }
        else
        {
            var entry = new Entry { Cell = cell, Cost = cost };
            if (found) overrides[i] = entry;
            else
            {
                _index.Add(cell, overrides.Count);
                overrides.Add(entry);
            }
        }
        // A stale lower bound is safe when a cheap cell is removed.
        if (cost > 0) _minimum = Math.Min(_minimum, cost);
        NotifyNavigationChanged(cell, cell);
    }

    /// <summary>Block a cell or restore the default entry cost.</summary>
    public void SetWalkable(int x, int y, bool walkable) => SetMoveCost(x, y, walkable ? 1 : 0);

    /// <inheritdoc/>
    public override void OnValidate()
    {
        _index = null;
        MarkGridChanged();
    }
}
