// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Tilemaps;

/// <summary>
/// Per-direction constraints on a terrain rule. Positive values are stable terrain IDs.
/// Zero uses the rule's normal masks. Empty and Any are independent of the center terrain.
/// </summary>
[Serializable]
public record struct TerrainNeighbours
{
    /// <summary>Only a genuinely empty cell matches, excluding manually placed tiles.</summary>
    public const int Empty = -1;
    /// <summary>Leave this direction unconstrained in the atlas painter.</summary>
    public const int Any = -2;

    /// <summary>North neighbour.</summary>
    public int North;
    /// <summary>East neighbour.</summary>
    public int East;
    /// <summary>South neighbour.</summary>
    public int South;
    /// <summary>West neighbour.</summary>
    public int West;
    /// <summary>NorthEast neighbour.</summary>
    public int NorthEast;
    /// <summary>SouthEast neighbour.</summary>
    public int SouthEast;
    /// <summary>SouthWest neighbour.</summary>
    public int SouthWest;
    /// <summary>NorthWest neighbour.</summary>
    public int NorthWest;

    /// <summary>Get or set the constraint on a single edge or corner.</summary>
    public int this[Neighbours direction]
    {
        readonly get => direction switch
        {
            Neighbours.North => North,
            Neighbours.East => East,
            Neighbours.South => South,
            Neighbours.West => West,
            Neighbours.NorthEast => NorthEast,
            Neighbours.SouthEast => SouthEast,
            Neighbours.SouthWest => SouthWest,
            Neighbours.NorthWest => NorthWest,
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        set
        {
            switch (direction)
            {
                case Neighbours.North: North = value; break;
                case Neighbours.East: East = value; break;
                case Neighbours.South: South = value; break;
                case Neighbours.West: West = value; break;
                case Neighbours.NorthEast: NorthEast = value; break;
                case Neighbours.SouthEast: SouthEast = value; break;
                case Neighbours.SouthWest: SouthWest = value; break;
                case Neighbours.NorthWest: NorthWest = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(direction));
            }
        }
    }

    /// <summary>Directions explicitly painted with terrain IDs, Empty or Any.</summary>
    public readonly Neighbours Directions => ~Connections(0);

    internal readonly Neighbours Connections(int id)
    {
        Neighbours mask = 0;
        if (North == id) mask |= Neighbours.North;
        if (East == id) mask |= Neighbours.East;
        if (South == id) mask |= Neighbours.South;
        if (West == id) mask |= Neighbours.West;
        if (NorthEast == id) mask |= Neighbours.NorthEast;
        if (SouthEast == id) mask |= Neighbours.SouthEast;
        if (SouthWest == id) mask |= Neighbours.SouthWest;
        if (NorthWest == id) mask |= Neighbours.NorthWest;
        return mask;
    }

    internal readonly bool Matches(in TerrainNeighbours cells) =>
        Match(North, cells.North) && Match(East, cells.East) &&
        Match(South, cells.South) && Match(West, cells.West) &&
        Match(NorthEast, cells.NorthEast) && Match(SouthEast, cells.SouthEast) &&
        Match(SouthWest, cells.SouthWest) && Match(NorthWest, cells.NorthWest);

    // Raw negative cell values encode placed tiles. Never compare those to the sentinel IDs.
    private static bool Match(int target, int cell) =>
        target is 0 or Any || (target == Empty ? cell == 0 : target > 0 && cell == target);
}
