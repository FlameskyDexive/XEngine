// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime;

namespace XEngine.Tilemaps;

/// <summary>Clockwise sides followed by clockwise corners. North is positive cell Y.</summary>
[Flags]
public enum Neighbours : byte
{
    /// <summary>No constraints.</summary>
    None = 0,
    /// <summary>Up.</summary>
    North = 1,
    /// <summary>Right.</summary>
    East = 2,
    /// <summary>Down.</summary>
    South = 4,
    /// <summary>Left.</summary>
    West = 8,
    /// <summary>Upper right.</summary>
    NorthEast = 16,
    /// <summary>Lower right.</summary>
    SouthEast = 32,
    /// <summary>Lower left.</summary>
    SouthWest = 64,
    /// <summary>Upper left.</summary>
    NorthWest = 128
}

/// <summary>Layout of each brush's contiguous block of atlas tiles.</summary>
public enum TerrainMode
{
    /// <summary>47 canonical masks in ascending order, with diagonals gated by both sides.</summary>
    SidesAndCorners,
    /// <summary>16 combinations of edges.</summary>
    Sides,
    /// <summary>16 combinations of diagonal contacts.</summary>
    Corners,
    /// <summary>Use the first tile unless a rule overrides it.</summary>
    Single
}

/// <summary>Optional ordered override. Unspecified directions match anything.</summary>
[Serializable]
public sealed class TerrainRule
{
    /// <summary>Zero checks the current terrain, -1 checks empty space, positive checks that terrain ID.</summary>
    public int CompareTo;
    /// <summary>These directions must match CompareTo.</summary>
    public Neighbours Required;
    /// <summary>These directions must differ from CompareTo.</summary>
    public Neighbours Forbidden;
    /// <summary>Independent terrain IDs per direction. Zero leaves the existing mask test unchanged.</summary>
    public TerrainNeighbours Terrains;
    /// <summary>Absolute atlas index of the first variant.</summary>
    public int Tile;
    /// <summary>Number of consecutive alternatives chosen deterministically per cell.</summary>
    public int Variants = 1;
}

/// <summary>Brush and atlas mapping. IDs remain stable when the palette is reordered.</summary>
[Serializable]
public sealed class TerrainBrush
{
    /// <summary>Positive ID stored in the map.</summary>
    public int Id = 1;
    /// <summary>Label in the painter.</summary>
    public string Name = "Terrain";
    /// <summary>First atlas index in this brush's block.</summary>
    public int FirstTile;
    /// <summary>How to connect adjacent cells.</summary>
    public TerrainMode Mode;
    /// <summary>First match wins. Overrides see all eight neighbours before corner gating.</summary>
    public List<TerrainRule> Rules = [];

    internal static List<TerrainBrush> Starter() =>
    [
        new() { Id = 1, Name = "Meadow", FirstTile = 0 },
        new() { Id = 2, Name = "Sand", FirstTile = 47 },
        new() { Id = 3, Name = "Water", FirstTile = 94 }
    ];

    // Keep editor diagnostics and runtime matching on exactly the same predicate.
    private static bool Matches(TerrainRule rule, in TerrainNeighbours neighbours, Neighbours same)
    {
        Neighbours mask = rule.CompareTo == 0 ? same : neighbours.Connections(Math.Max(0, rule.CompareTo));
        return (mask & rule.Required) == rule.Required && (mask & rule.Forbidden) == 0 &&
            rule.Terrains.Matches(in neighbours);
    }

    /// <summary>Write matching zero-based rule indices in priority order. Returns total matches,
    /// even when the buffer is shorter. Zero means the layout fallback was used.</summary>
    public int GetMatchingRules(Tilemap map, int x, int y, Span<int> indices,
        IReadOnlyDictionary<(int, int), int>? edits = null)
    {
        var neighbours = map.ReadNeighbours(x, y, edits);
        Neighbours same = neighbours.Connections(Id);
        int count = 0;
        for (int i = 0; i < Rules.Count; i++)
        {
            if (Rules[i] is not { } rule || !Matches(rule, in neighbours, same)) continue;
            if (count < indices.Length) indices[count] = i;
            count++;
        }
        return count;
    }

    internal int Resolve(Tilemap map, int x, int y, IReadOnlyDictionary<(int, int), int>? edits)
    {
        // All rules see the same eight cells, including uncommitted brush previews.
        var neighbours = map.ReadNeighbours(x, y, edits);
        Neighbours same = neighbours.Connections(Id);
        for (int i = 0; i < Rules.Count; i++)
        {
            if (Rules[i] is not { } rule || !Matches(rule, in neighbours, same)) continue;
            if (rule.Variants <= 1) return rule.Tile;
            uint hash = unchecked((uint)x * 0x9e3779b9u + (uint)y * 0x85ebca6bu + (uint)Id);
            hash = unchecked((hash ^ (hash >> 16)) * 0x7feb352du);
            return rule.Tile + (int)((hash ^ (hash >> 15)) % rule.Variants);
        }
        return FirstTile + Offset(Mode, same);
    }

    private static readonly byte[] s_offsets = BuildOffsets();

    private static byte[] BuildOffsets()
    {
        var table = new byte[256];
        byte next = 0;
        for (int raw = 0; raw < table.Length; raw++)
        {
            int sides = raw & 15;
            // NE needs N + E, SE needs E + S, and so on. An isolated diagonal
            // must never bridge empty space or remove a concave corner.
            int allowed = sides & ((sides >> 1) | (sides << 3));
            int canonical = sides | (raw & (allowed << 4));
            table[raw] = raw == canonical ? next++ : table[canonical];
        }
        return table;
    }

    /// <summary>Convert an eight-neighbour mask to its zero-based offset within the brush.</summary>
    public static int Offset(TerrainMode mode, Neighbours mask) => mode switch
    {
        TerrainMode.Sides => (int)mask & 15,
        TerrainMode.Corners => (int)mask >> 4,
        TerrainMode.SidesAndCorners => s_offsets[(byte)mask],
        _ => 0
    };
}
