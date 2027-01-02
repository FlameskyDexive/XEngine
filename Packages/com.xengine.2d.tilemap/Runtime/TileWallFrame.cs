// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

public partial class TilemapCollider2D
{
    // A repeated row has a fixed set of local pieces, optional full-width rails,
    // and pairs of end caps that can be replaced by a single divider at each seam.
    private sealed partial class WallFrame
    {
        private readonly List<ConvexPart> _middle, _end;
        private readonly List<ConvexPart>?[] _heads = new List<ConvexPart>?[32];
        private readonly ConvexPart[] _left;
        private readonly Rail[] _rails;
        internal int Capacity { get; private set; }
        internal bool SkipPairs { get; private set; }
        internal int SingleStyle;

        // Filling just one gap between two established runs need not destroy either
        // neighbour's contacts. Leave that tile independent until the next full bake.
        // New rows and contiguous brush strokes still coalesce as they are painted.
        internal bool FillsGap(Chunk chunk, int index, int style)
        {
            int x = index & 31;
            return x is >= 2 and <= 29 && chunk.Polygons is { } tiles && tiles.Dirty[index >> 5] == 0 &&
                chunk.Styles is { } styles && styles[index - 1] == style && styles[index - 2] == style &&
                styles[index + 1] == style && styles[index + 2] == style;
        }

        internal static WallFrame? TryCreate(Float2[] solid, Float2[] hole, Contact outer, Contact inner)
        {
            if (!Rectangle(solid, out var lo, out var hi) || lo != Float2.Zero || hi != Float2.One ||
                !Rectangle(hole, out var min, out var max)) return null;
            return new WallFrame(min, max, outer, inner);
        }

        private static bool Rectangle(Float2[] ring, out Float2 min, out Float2 max)
        {
            min = max = ring[0];
            if (ring.Length != 4) return false;
            // Simplicity and nonzero area have already been checked.
            for (int i = 0; i < 4; i++)
            {
                var p = ring[i];
                var next = ring[(i + 1) & 3];
                if (p.X != next.X && p.Y != next.Y) return false;
                min = new Float2(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y));
                max = new Float2(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y));
            }
            return true;
        }

        // Common single-hole case. Keep the four original inner trapezoids up to
        // the midpoints used by SplitWalls, without running the general sweep.
        private WallFrame(Float2 min, Float2 max, Contact outer, Contact inner)
        {
            float l = min.X * .5f, r = (1 + max.X) * .5f;
            float b = min.Y * .5f, t = (1 + max.Y) * .5f;
            Float2 br = new(max.X, min.Y), tl = new(min.X, max.Y);
            _end = [
                new([new(l, b), new(r, b), br, min], inner),
                new([new(r, b), new(r, t), max, br], inner),
                new([new(r, t), new(l, t), tl, max], inner),
                new([new(l, t), new(l, b), min, tl], inner)
            ];
            _middle = [.. _end, Box(r, b, 1 + l, t, outer)];
            _end.Add(Box(r, b, 1, t, outer));
            _left = [Box(0, b, l, t, outer)];
            _rails = [new(0, b, outer), new(t, 1, outer)];
            Capacity = 8;
        }

        private readonly record struct Rail(float Bottom, float Top, Contact Contact);

        private static ConvexPart Box(float l, float b, float r, float t, Contact contact) =>
            new([new(l, b), new(r, b), new(r, t), new(l, t)], contact);

        internal List<ConvexPart> Single => Head(1);

        // Keep the shared prefix stable so changing length only replaces the rails.
        private List<ConvexPart> Head(int length)
        {
            if (_heads[length - 1] is { } cached) return cached;
            var parts = new List<ConvexPart>(_middle.Count + _left.Length + _rails.Length);
            parts.AddRange(length == 1 ? _end : _middle);
            parts.AddRange(_left);
            foreach (var rail in _rails) parts.Add(Box(0, rail.Bottom, length, rail.Top, rail.Contact));
            return _heads[length - 1] = parts;
        }

        internal List<ConvexPart> Parts(int[] styles, int index)
        {
            int column = index & 31, style = styles[index];
            if (column != 0 && styles[index - 1] == style)
            {
                if (column < 31 && styles[index + 1] == style) return _middle;
                return SkipPairs && (column < 2 || styles[index - 2] != style) ? Single : _end;
            }
            int length = styles.AsSpan(index, 32 - column).IndexOfAnyExcept(style);
            return Head(length < 0 ? 32 - column : length);
        }
    }
}
