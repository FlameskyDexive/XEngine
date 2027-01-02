// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

public partial class TilemapCollider2D
{
    // Isolated angled outlines often have no straight bands. For simple polygons
    // try LibTess instead of ear clipping. For holes try the other sweep axis.
    // A quarter turn only swaps and negates coordinates, so no snapping is needed.
    private static void TryAlternateDecomposition(TileCollisionRule rule, List<ConvexPart> parts)
    {
        var contact = parts[0].Contact;
        if (contact.OneWay) return;
        foreach (var part in parts)
            if (!Same(contact, part.Contact)) return;

        int vertices = 0;
        bool angled = false;
        for (int i = 0; i < rule.ContourCount; i++)
        {
            var ring = rule.GetContourPoints(i);
            vertices += ring.Length;
            if (vertices > 128) return;
            var a = ring[^1];
            foreach (var b in ring)
            {
                angled |= a.X != b.X && a.Y != b.Y;
                a = b;
            }
        }
        if (!angled) return;

        bool rotate = rule.ContourCount > 1;
        var rings = new Float2[rule.ContourCount][];
        for (int i = 0; i < rings.Length; i++)
        {
            var ring = rule.GetContourPoints(i);
            if (!rotate) { rings[i] = ring; continue; }
            rings[i] = new Float2[ring.Length];
            for (int j = 0; j < ring.Length; j++) rings[i][j] = new(ring[j].Y, -ring[j].X);
        }
        var faces = new List<List<Float2>>(parts.Count);
        TilePolygonDecomposer.DecomposeContours(rings, faces, preserveBoundaryVertices: true);
        if (faces.Count == 0 || faces.Count >= parts.Count) return;
        double area = 0;
        foreach (var part in parts) area += TilePolygonDecomposer.SignedArea2(part.Vertices);
        foreach (var face in faces) area -= TilePolygonDecomposer.SignedArea2(face);
        if (Math.Abs(area) > 1e-6) return;
        parts.Clear();
        foreach (var face in faces)
        {
            if (rotate)
                for (int j = 0; j < face.Count; j++) face[j] = new(-face[j].Y, face[j].X);
            parts.Add(new ConvexPart(face, contact));
        }
    }

    private sealed partial class WallFrame
    {
        // At two consecutive vertex heights a convex piece intersects the band in
        // a trapezoid (possibly a triangle). Store the two X intervals left to right.
        private readonly record struct Band(float Bottom, float Top, Float2 Low, Float2 High, Contact Contact)
            : IComparable<Band>
        {
            public int CompareTo(Band other)
            {
                int order = Low.X.CompareTo(other.Low.X);
                return order != 0 ? order : High.X.CompareTo(other.High.X);
            }

            internal ConvexPart Part()
            {
                var points = new List<Float2>(4) { new(Low.X, Bottom) };
                if (Low.X != Low.Y) points.Add(new(Low.Y, Bottom));
                points.Add(new(High.Y, Top));
                if (High.X != High.Y) points.Add(new(High.X, Top));
                return new ConvexPart(points, Contact);
            }
        }

        private WallFrame(List<ConvexPart> local, List<Band> seams, List<Band> left, List<Band> right, List<Rail> rails)
        {
            _rails = rails.ToArray();
            _left = new ConvexPart[left.Count];
            _middle = new List<ConvexPart>(local.Count + seams.Count);
            _middle.AddRange(local);
            _end = local;
            for (int i = 0; i < left.Count; i++) _left[i] = left[i].Part();
            foreach (var s in seams) _middle.Add(s.Part());
            foreach (var s in right) _end.Add(s.Part());
        }

        // This is a second candidate at rule compile time, never per placement.
        // Work on the already attributed convex pieces, not the original outlines:
        // nested islands and different wall materials then need no special cases.
        internal static WallFrame? Pack(ref List<ConvexPart> parts)
        {
            var levels = new List<float>(parts.Count * 4);
            int fixedCount = 0;
            foreach (var part in parts)
            {
                // The one-way support plane depends on the individual convex hull.
                if (part.Contact.OneWay) { fixedCount++; continue; }
                foreach (var p in part.Vertices) levels.Add(p.Y);
            }
            if (parts.Count - fixedCount < 2) return null;
            levels.Sort();
            var row = new Band[parts.Count - fixedCount];
            var local = new List<Band>();
            var seams = new List<Band>();
            var leftCaps = new List<Band>();
            var rightCaps = new List<Band>();
            var rails = new List<Rail>();
            float bottom = levels[0];
            foreach (float top in levels)
            {
                if (top == bottom) continue;
                // Do not introduce thin slivers that Box2D could weld away.
                if (top - bottom < .01f) return null;
                int count = 0;
                foreach (var part in parts)
                {
                    if (part.Contact.OneWay || !Slice(part, bottom, top, out var band)) continue;
                    row[count++] = band;
                }
                bottom = top;
                if (count == 0) continue;
                var spans = row.AsSpan(0, count);
                spans.Sort();
                int last = 0;
                for (int i = 1; i < count; i++)
                {
                    var a = spans[last];
                    var b = spans[i];
                    // Both endpoints must coincide. Never bridge a narrow gap or
                    // remove an interface between different physical materials.
                    if (a.Low.Y == b.Low.X && a.High.Y == b.High.X && Same(a.Contact, b.Contact))
                        spans[last] = a with { Low = new(a.Low.X, b.Low.Y), High = new(a.High.X, b.High.Y) };
                    else spans[++last] = b;
                }

                for (int i = 0; i <= last; i++)
                {
                    var s = spans[i];
                    if (s.Low.Y - s.Low.X is > 0 and < .01f || s.High.Y - s.High.X is > 0 and < .01f)
                        return null;
                }
                int first = 0;
                var left = spans[0];
                var right = spans[last];
                if (left.Low.X == 0 && left.High.X == 0 && right.Low.Y == 1 && right.High.Y == 1 &&
                    Same(left.Contact, right.Contact))
                {
                    if (last == 0)
                    {
                        rails.Add(new Rail(left.Bottom, top, left.Contact));
                        continue;
                    }
                    // Keep end caps separate: an uninterrupted left wall can
                    // face several shorter walls on the right, or vice versa.
                    Append(leftCaps, left);
                    Append(rightCaps, right);
                    Append(seams, new Band(left.Bottom, top, new(right.Low.X, 1 + left.Low.Y),
                        new(right.High.X, 1 + left.High.Y), left.Contact));
                    first++;
                    last--;
                }
                for (int i = first; i <= last; i++) Append(local, spans[i]);
                if (local.Count + seams.Count + fixedCount > parts.Count) return null;
            }

            int repeating = local.Count + seams.Count + fixedCount;
            int ends = leftCaps.Count + rightCaps.Count + rails.Count - seams.Count;
            int single = repeating + ends;
            // Some asymmetric ends pay for themselves only on the third tile.
            // In that case a pair keeps the original decomposition on both tiles.
            if (repeating >= parts.Count || 3 * repeating + ends > 3 * parts.Count) return null;
            var common = new List<ConvexPart>(repeating);
            foreach (var part in parts)
                if (part.Contact.OneWay) common.Add(part);
            foreach (var band in local) common.Add(band.Part());
            if (seams.Count == 0 && rails.Count == 0)
            {
                parts = common;
                return null;
            }

            var frame = new WallFrame(common, seams, leftCaps, rightCaps, rails);
            if (single > parts.Count) frame._heads[0] = parts;
            else parts = frame.Single;
            if (2 * repeating + ends > 2 * parts.Count)
            {
                frame.SkipPairs = true;
                frame._heads[1] = parts;
            }
            frame.Capacity = Math.Max(parts.Count, repeating + leftCaps.Count + rails.Count);
            return frame;
        }

        private static void Append(List<Band> bands, Band next)
        {
            // Rejoin rectangles split by unrelated vertex heights, keeping the
            // number of pieces independent of events elsewhere on the tile.
            if (next.Low == next.High)
            {
                for (int i = bands.Count - 1; i >= 0; i--)
                {
                    var prev = bands[i];
                    if (prev.Top == next.Bottom && prev.Low == next.Low && prev.High == next.Low &&
                        Same(prev.Contact, next.Contact))
                    {
                        bands[i] = prev with { Top = next.Top };
                        return;
                    }
                }
            }
            bands.Add(next);
        }

        private static bool Slice(ConvexPart part, float bottom, float top, out Band band)
        {
            // CCW descending edges are on the left. Interpolate both traversals
            // from the lower endpoint to get identical values on a shared seam.
            var points = part.Vertices;
            var a = points[^1];
            float l = 0, r = 0, u = 0, v = 0;
            int hits = 0;
            foreach (var b in points)
            {
                if (a.Y <= bottom && b.Y >= top)
                {
                    r = X(a, b, bottom);
                    v = X(a, b, top);
                    hits++;
                }
                else if (b.Y <= bottom && a.Y >= top)
                {
                    l = X(b, a, bottom);
                    u = X(b, a, top);
                    hits++;
                }
                if (hits == 2) break;
                a = b;
            }
            band = new Band(bottom, top, new(l, r), new(u, v), part.Contact);
            return hits == 2;

            static float X(Float2 a, Float2 b, float y) =>
                y == a.Y ? a.X : y == b.Y ? b.X : (float)(a.X + ((double)b.X - a.X) * (y - a.Y) / (b.Y - a.Y));
        }
    }
}
