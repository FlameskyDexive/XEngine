// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

public partial class TilemapCollider2D
{
    // Resolve materials, ownership and wall boundaries once per rule. All placements share
    // the resulting vertices and contacts, including during incremental cell replacement.
    private List<ConvexPart> CompileContours(TileCollisionRule rule, Contact fallback, out WallFrame? frame)
    {
        frame = null;
        var faces = new List<List<Float2>>();
        int count = rule.ContourCount;
        var result = new List<ConvexPart>(count);
        bool holes = false, overrides = false;
        for (int i = 0; i < count; i++)
        {
            holes |= i > 0 && rule.AdditionalContours[i - 1].IsHole;
            overrides |= !IsTrigger && rule.GetContourPhysics(i).Overrides;
        }
        if (!holes)
        {
            // Direct ownership, including all pieces of a concave solid.
            for (int i = 0; i < count; i++)
            {
                var contact = overrides ? Apply(rule.GetContourPhysics(i), fallback) : fallback;
                TilePolygonDecomposer.Decompose(rule.GetContourPoints(i), faces);
                foreach (var face in faces) result.Add(new ConvexPart(face, contact));
                faces.Clear();
            }
            return result;
        }

        var rings = new Float2[count][];
        for (int i = 0; i < count; i++) rings[i] = rule.GetContourPoints(i);
        if (!overrides)
        {
            TilePolygonDecomposer.DecomposeContours(rings, faces);
            foreach (var face in faces) result.Add(new ConvexPart(face, fallback));
            return result;
        }

        // Resolve solids first. A hole can precede its enclosing solid in the serialized list.
        var contacts = new Contact[count];
        for (int i = 0; i < count; i++)
            if (i == 0 || !rule.AdditionalContours[i - 1].IsHole)
                contacts[i] = Apply(rule.GetContourPhysics(i), fallback);
        bool separateWalls = false;
        for (int i = 1; i < count; i++)
        {
            if (!rule.AdditionalContours[i - 1].IsHole) continue;
            var parent = contacts[rule.GetParentSolid(i)];
            contacts[i] = Apply(rule.GetContourPhysics(i), parent);
            separateWalls |= !Same(contacts[i], parent);
        }
        if (separateWalls && count == 2 && !contacts[0].OneWay &&
            WallFrame.TryCreate(rings[0], rings[1], contacts[0], contacts[1]) is { } rectangle)
        {
            frame = rectangle;
            return rectangle.Single;
        }
        // Two collinear hole floors can share one convex face. Keep their endpoints
        // until after assigning contacts, otherwise the first floor wins for both.
        TilePolygonDecomposer.DecomposeContours(rings, faces, preserveBoundaryVertices: separateWalls);
        Dictionary<(Float2, Float2), int>? edges = null;
        if (separateWalls)
        {
            edges = new();
            for (int i = 0; i < count; i++)
            {
                var ring = rings[i];
                var previous = ring[^1];
                foreach (var point in ring)
                {
                    edges[(previous, point)] = i;
                    previous = point;
                }
            }
        }
        foreach (var face in faces)
        {
            // The average of a convex face's vertices lies strictly inside its solid.
            Float2 center = default;
            foreach (var p in face) center += p;
            center /= face.Count;
            var owner = contacts[rule.FindSolid(center)];
            if (edges != null) SplitWalls(edges, face, contacts, owner, center, result);
            else result.Add(new ConvexPart(face, owner));
        }
        return result;
    }

    private Contact Apply(TileContourPhysics settings, Contact fallback)
    {
        if (!settings.Overrides) return fallback;
        settings.Material.EnsureLoaded();
        var material = settings.Material.ResWeak ?? fallback.Material;
        if (ReferenceEquals(material, SharedMaterial)) material = null;
        return new Contact(settings.ResolveOneWay(fallback.OneWay), material);
    }

    private static bool Same(Contact a, Contact b) =>
        a.OneWay == b.OneWay && ReferenceEquals(a.Material, b.Material);

    // Box2D stores one material per convex shape. When two boundary edges of a face need
    // different contacts, cut through the midpoints of the internal seams between them.
    // Non-touching contours guarantee at least one seam between different boundaries.
    private static void SplitWalls(Dictionary<(Float2, Float2), int> edges, List<Float2> face,
        Contact[] contacts, Contact owner, Float2 center, List<ConvexPart> result)
    {
        int n = face.Count, last = -1;
        Span<int> boundaries = stackalloc int[TilePolygonDecomposer.MaxConvexVertices];
        for (int i = 0; i < n; i++)
        {
            Float2 a = face[i], b = face[(i + 1) % n];
            if (!edges.TryGetValue((a, b), out int index) && !edges.TryGetValue((b, a), out index))
                index = -1;
            boundaries[i] = index;
            if (index >= 0) last = index;
        }
        Span<int> cuts = stackalloc int[TilePolygonDecomposer.MaxConvexVertices];
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            int index = boundaries[i];
            if (index < 0) continue;
            if (!Same(contacts[last], contacts[index])) cuts[count++] = i;
            last = index;
        }
        if (count == 0)
        {
            result.Add(new ConvexPart(face, last < 0 ? owner : contacts[last]));
            return;
        }

        // Splitting along one straight side would leave a zero-area piece. A fan
        // keeps those edges separate, also handling three or more contact regions.
        Float2 first = face[cuts[0]], prev = face[(cuts[0] + n - 1) % n];
        if (count > 2 || (TileCollisionRule.Side(prev, first, face[cuts[1]]) == 0 &&
            TileCollisionRule.Side(prev, first, face[(cuts[1] + n - 1) % n]) == 0))
        {
            for (int i = 0; i < n; i++)
            {
                var contact = boundaries[i] < 0 ? owner : contacts[boundaries[i]];
                result.Add(new ConvexPart([face[i], face[(i + 1) % n], center], contact));
            }
            return;
        }

        // Each arc has at least two original vertices, so even the longest arc plus
        // its two midpoints fits within the original face's Box2D vertex limit.
        for (int c = 0; c < count; c++)
        {
            int start = cuts[c], end = cuts[(c + 1) % count];
            int length = (end - start + n) % n;
            var piece = new List<Float2>(length + 2) { Midpoint(start) };
            for (int j = 0; j < length; j++) piece.Add(face[(start + j) % n]);
            piece.Add(Midpoint(end));
            result.Add(new ConvexPart(piece, contacts[boundaries[start]]));
        }

        Float2 Midpoint(int index) => (face[(index + n - 1) % n] + face[index]) * .5f;
    }
}
