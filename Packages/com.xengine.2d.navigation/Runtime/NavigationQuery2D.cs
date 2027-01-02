// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

// One affine basis per search. Project a world-space disk onto both cell axes.
// Non-orthogonal grids use conservative clearance at the corners.
internal readonly struct NavigationQuery2D
{
    private readonly IGridData2D _map;
    private readonly NavigationSpace2D? _space;
    private readonly Float2 _origin, _x, _y;
    private readonly float _width, _height, _radius;
    private readonly bool _orthogonal, _hex;
    internal readonly int Margin;

    internal NavigationQuery2D(IGridData2D map, float radius)
    {
        _map = map;
        _radius = float.IsFinite(radius) ? Math.Max(0, radius) : 0;
        _width = _height = 1;
        _orthogonal = true;
        if (map is GridLayer2D layer)
        {
            _space = NavigationSpace2D.Find(layer);
            if (_radius == 0 && _space is not { Obstacles.Count: > 0 }) return;
            _origin = XY(layer.GetCellCenterWorld(0, 0));
            _x = XY(layer.GetCellCenterWorld(1, 0)) - _origin;
            _y = XY(layer.GetCellCenterWorld(0, 1)) - _origin;
            _hex = layer.LayoutGrid?.Layout == GridLayout.Hexagon;
            var row = _hex ? _y - _x * .5f : _y;
            float cross = MathF.Abs(_x.X * row.Y - _x.Y * row.X);
            _width = cross / MathF.Max(1e-6f, Float2.Length(row));
            _height = cross / MathF.Max(1e-6f, Float2.Length(_x));
            _orthogonal = MathF.Abs(Float2.Dot(_x, row)) < 1e-5f * cross;
        }
        float cells = _radius / MathF.Max(1e-6f, Math.Min(_width, _height));
        Margin = (int)Math.Min(1025, MathF.Ceiling(cells * (_hex ? 1.5f : 1)));
    }

    internal static Float2 XY(Float3 p) => new(p.X, p.Y);

    internal Float2 Center(Int2 cell) => _origin + _x * cell.X + _y * cell.Y;

    internal bool Walkable(Int2 cell) => _map.HasCost(cell.X, cell.Y) && Clear(cell, cell);

    internal bool Clear(Int2 from, Int2 to)
    {
        if (_space is { Obstacles.Count: > 0 } && !_space.CanPass(Center(from), Center(to), _radius, true)) return false;
        return _radius == 0 || (_radius * 2 <= Math.Min(_width, _height) && !_hex)
            || Fits(to, 0, 0);
    }

    // Bound every turn, including a long step after a frame hitch. A straight A* edge
    // has already been validated and does not need repeated WorldToCell conversions.
    internal bool CanSteer(GridLayer2D map, Float3 origin, Float2 step)
    {
        float interval = Math.Min(_width, _height) * .25f;
        if (interval <= 0) return false;
        float segments = MathF.Ceiling(Float2.Length(step) / interval);
        if (segments > 256) return false;
        int n = Math.Max(1, (int)segments);
        Float2 from = XY(origin);
        for (int i = 1; i <= n; i++)
        {
            var p = from + step * ((float)i / n);
            if (!Fits(p, map.WorldToCell(new Float3(p.X, p.Y, origin.Z)))) return false;
        }
        return true;
    }

    // Account for off-center targets and local steering as well as A* waypoints.
    internal bool Fits(Float2 p, Int2 cell)
    {
        if (!_map.HasCost(cell.X, cell.Y)) return false;
        if (_radius <= 0) return true;
        var d = p - Center(cell);
        float cross = _x.X * _y.Y - _x.Y * _y.X;
        if (Math.Abs(cross) < 1e-10f) return false;
        float x = (d.X * _y.Y - d.Y * _y.X) / cross;
        float y = (d.Y * _x.X - d.X * _x.Y) / cross;
        return Fits(cell, _hex ? x + y * .5f : x, y);
    }

    private bool Fits(Int2 cell, float x, float y)
    {
        if (Margin > 1024 || _width <= 0 || _height <= 0) return false;
        int reach = Margin + (_hex ? 1 : 0);
        for (int j = -reach; j <= reach; j++)
        {
            float dy = Math.Max(0, Math.Abs(j - y) - .5f) * _height;
            if (dy >= _radius) continue;
            for (int i = -reach; i <= reach; i++)
            {
                if (i == 0 && j == 0) continue;
                float dx = Math.Max(0, Math.Abs(i + (_hex ? j * .5f : 0) - x) - .5f) * _width;
                if (dx >= _radius || _orthogonal && dx * dx + dy * dy >= _radius * _radius) continue;
                long cx = (long)cell.X + i, cy = (long)cell.Y + j;
                if (cx < int.MinValue || cx > int.MaxValue || cy < int.MinValue || cy > int.MaxValue ||
                    !_map.HasCost((int)cx, (int)cy)) return false;
            }
        }
        return true;
    }
}
