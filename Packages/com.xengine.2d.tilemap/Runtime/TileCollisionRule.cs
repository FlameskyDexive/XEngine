// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Tilemaps;

/// <summary>Atlas rules match both fixed tiles and the final tile of a connected terrain.</summary>
public enum TileCollisionSource
{
    /// <summary>Logical terrain brush ID.</summary>
    Terrain,
    /// <summary>Resolved or manually painted atlas tile number.</summary>
    AtlasTile
}

/// <summary>Slopes are solid below the diagonal. Coordinates start at the lower left.</summary>
public enum TileCollisionShape
{
    /// <summary>Fill the entire cell and merge compatible neighbours.</summary>
    FullCell,
    /// <summary>Triangle rising from bottom left to top right.</summary>
    SlopeUpRight,
    /// <summary>Triangle rising from bottom right to top left.</summary>
    SlopeUpLeft,
    /// <summary>Use the primary polygon and any additional solid or hole contours.</summary>
    Polygon,
    /// <summary>Skip physics for this tile.</summary>
    Empty
}

/// <summary>Whether a contour uses the default contact direction or explicitly overrides it.</summary>
public enum TilePlatformMode
{
    /// <summary>Use the tile rule, or the surrounding solid for a hole.</summary>
    Inherit,
    /// <summary>Block from both sides even on a one-way tile.</summary>
    TwoWay,
    /// <summary>Only support a descending body on the upper surface.</summary>
    OneWay
}

/// <summary>Independent overrides for the material and contact direction of a single contour.</summary>
[Serializable]
public sealed class TileContourPhysics
{
    /// <summary>An empty asset reference inherits the material.</summary>
    public AssetRef<PhysicsMaterial2D> Material;
    /// <summary>Contact direction, inherited by default.</summary>
    public TilePlatformMode Platform;

    internal bool Overrides => Platform != TilePlatformMode.Inherit || !Material.IsExplicitNull;

    /// <summary>Resolve the platform setting against a tile or surrounding solid.</summary>
    public bool ResolveOneWay(bool inherited) => Platform == TilePlatformMode.Inherit ? inherited : Platform == TilePlatformMode.OneWay;
}

/// <summary>An additional closed boundary in normalized tile coordinates.</summary>
[Serializable]
public sealed class TileCollisionContour
{
    /// <summary>Holes must be inside solid regions. Solids may also form islands inside holes.</summary>
    public bool IsHole;
    /// <summary>Vertices in either winding, without a duplicate closing vertex.</summary>
    public Float2[] Points = [];
    /// <summary>Physics of the solid or the inner wall of a hole.</summary>
    public TileContourPhysics Physics = new();
}

/// <summary>Collision settings shared by all occurrences of a terrain ID or atlas index.</summary>
[Serializable]
public sealed class TileCollisionRule
{
    /// <summary>Kind of identifier to match.</summary>
    public TileCollisionSource Source;
    /// <summary>Positive terrain ID or zero-based atlas tile index.</summary>
    public int Id = 1;
    /// <summary>Geometry in cell coordinates.</summary>
    public TileCollisionShape Shape;
    /// <summary>Only block contacts on the upper surface while descending.</summary>
    public bool OneWay;
    /// <summary>Overrides the collider's shared material for this rule.</summary>
    public AssetRef<PhysicsMaterial2D> Material;
    /// <summary>First solid outline in [0,1]². Either winding is accepted. Do not repeat the first point.</summary>
    [ShowIf(nameof(Shape), TileCollisionShape.Polygon)]
    public Float2[] Points = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];

    /// <summary>Optional overrides for the first solid contour defined by Points.</summary>
    [ShowIf(nameof(Shape), TileCollisionShape.Polygon)]
    public TileContourPhysics PrimaryPhysics = new();

    /// <summary>Other solid outlines and holes, each with its own optional physics overrides.</summary>
    [ShowIf(nameof(Shape), TileCollisionShape.Polygon)]
    public List<TileCollisionContour> AdditionalContours = [];

    /// <summary>Count including the first solid outline.</summary>
    public int ContourCount => 1 + (AdditionalContours?.Count ?? 0);

    /// <summary>Get a boundary's vertices, with zero denoting the original solid polygon.</summary>
    public Float2[] GetContourPoints(int index) => (index == 0 ? Points : AdditionalContours[index - 1]?.Points) ?? [];

    /// <summary>Contour zero is the primary solid. Other indices follow AdditionalContours.</summary>
    public TileContourPhysics GetContourPhysics(int index) => index == 0
        ? PrimaryPhysics ??= new()
        : (AdditionalContours[index - 1] ??= new()).Physics ??= new();

    // A point inside an island is also inside every enclosing solid. The smallest
    // containing solid is its owner, independent of input order and winding.
    internal int FindSolid(Float2 point)
    {
        int owner = 0;
        float smallest = float.PositiveInfinity;
        for (int i = 0; i < ContourCount; i++)
        {
            if (i != 0 && AdditionalContours[i - 1] is not { IsHole: false }) continue;
            var ring = GetContourPoints(i);
            if (ring.Length < 3 || !Contains(ring, point)) continue;
            float area = Math.Abs(TilePolygonDecomposer.SignedArea2(ring));
            if (area < smallest)
            {
                smallest = area;
                owner = i;
            }
        }
        return owner;
    }

    /// <summary>For a hole, return the solid providing its inherited settings. Solids inherit the tile rule.</summary>
    public int GetParentSolid(int index) => index > 0 && AdditionalContours[index - 1] is { IsHole: true, Points.Length: > 0 } hole
        ? FindSolid(hole.Points[0]) : -1;

    /// <summary>Check simple, non-touching outlines with alternating solid and hole boundaries.</summary>
    public bool IsValidPolygon()
    {
        int count = ContourCount;
        if (!IsSimple(Points)) return false;
        if (count == 1) return true;
        for (int i = 1; i < count; i++)
        {
            var ring = GetContourPoints(i);
            if (!IsSimple(ring)) return false;
            for (int j = 0; j < i; j++)
            {
                var other = GetContourPoints(j);
                for (int a = 0; a < ring.Length; a++)
                    for (int b = 0; b < other.Length; b++)
                        if (Intersects(ring[a], ring[(a + 1) % ring.Length], other[b], other[(b + 1) % other.Length]))
                            return false;
            }
        }

        // Disjoint boundaries cannot change nesting depth along an edge. One point suffices.
        for (int i = 0; i < count; i++)
        {
            Float2 sample = GetContourPoints(i)[0];
            bool inside = false;
            for (int j = 0; j < count; j++)
                if (j != i && Contains(GetContourPoints(j), sample)) inside = !inside;
            if (inside != (i != 0 && AdditionalContours[i - 1].IsHole)) return false;
        }
        return true;
    }

    private static bool Contains(Float2[] ring, Float2 point)
    {
        bool inside = false;
        Float2 a = ring[^1];
        for (int i = 0; i < ring.Length; i++)
        {
            Float2 b = ring[i];
            if ((a.Y > point.Y) != (b.Y > point.Y) && (Side(a, b, point) > 0) == (b.Y > a.Y))
                inside = !inside;
            a = b;
        }
        return inside;
    }

    private static bool IsSimple(Float2[] ring)
    {
        if (ring is not { Length: >= 3 }) return false;
        int n = ring.Length;
        for (int i = 0; i < n; i++)
        {
            Float2 a = ring[i], b = ring[(i + 1) % n];
            if (!(a.X >= 0 && a.X <= 1 && a.Y >= 0 && a.Y <= 1) || a == b) return false;
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue;
                if (Intersects(a, b, ring[j], ring[(j + 1) % n])) return false;
            }
        }
        return Math.Abs(TilePolygonDecomposer.SignedArea2(ring)) > 1e-6f;
    }

    private static bool Intersects(Float2 a, Float2 b, Float2 c, Float2 d)
    {
        if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) < Math.Min(a.X, b.X) ||
            Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) || Math.Max(c.Y, d.Y) < Math.Min(a.Y, b.Y)) return false;
        return Side(a, b, c) * Side(a, b, d) <= 0 && Side(c, d, a) * Side(c, d, b) <= 0;
    }

    internal static double Side(Float2 a, Float2 b, Float2 p) =>
        ((double)b.X - a.X) * ((double)p.Y - a.Y) - ((double)b.Y - a.Y) * ((double)p.X - a.X);
}
