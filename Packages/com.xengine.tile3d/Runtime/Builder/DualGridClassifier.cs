// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Tile3D;

/// <summary>
/// Pure classification tables mapping 4-bit occupancy masks to canonical tile shapes and
/// clockwise Y-axis rotations (0/90/180/270 degrees).
/// </summary>
public static class DualGridClassifier
{
    /// <summary>
    /// Classifies a dual-grid vertex corner mask (SW=1, SE=2, NW=4, NE=8) into one of the
    /// six canonical shapes plus rotation around +Y.
    /// </summary>
    public static (TileShapeKind Shape, float RotationYDegrees) ClassifyDualCorner(int mask)
    {
        return (mask & 0xF) switch
        {
            0 => (TileShapeKind.Empty, 0f),
            15 => (TileShapeKind.Full, 0f),

            // Single corner occupied (base = SW)
            1 => (TileShapeKind.OuterCorner, 0f),
            2 => (TileShapeKind.OuterCorner, 90f),
            8 => (TileShapeKind.OuterCorner, 180f),
            4 => (TileShapeKind.OuterCorner, 270f),

            // Two adjacent corners occupied (base = SW | SE edge)
            3 => (TileShapeKind.Edge, 0f),
            10 => (TileShapeKind.Edge, 90f),
            12 => (TileShapeKind.Edge, 180f),
            5 => (TileShapeKind.Edge, 270f),

            // Two diagonally opposite corners occupied (base = SW | NE)
            9 => (TileShapeKind.DiagonalSaddle, 0f),
            6 => (TileShapeKind.DiagonalSaddle, 90f),

            // Three corners occupied (base missing NE)
            7 => (TileShapeKind.InnerCorner, 0f),
            11 => (TileShapeKind.InnerCorner, 90f),
            14 => (TileShapeKind.InnerCorner, 180f),
            13 => (TileShapeKind.InnerCorner, 270f),

            _ => (TileShapeKind.Empty, 0f),
        };
    }

    /// <summary>
    /// Classifies a cardinal 4-neighbor mask (N=1, E=2, S=4, W=8) into road/wall/pipe autotile shapes
    /// plus rotation around +Y.
    /// </summary>
    public static (TileShapeKind Shape, float RotationYDegrees) ClassifyCardinal(int mask)
    {
        return (mask & 0xF) switch
        {
            0 => (TileShapeKind.Isolated, 0f),

            // 1 neighbor (base = N)
            1 => (TileShapeKind.EndCap, 0f),
            2 => (TileShapeKind.EndCap, 90f),
            4 => (TileShapeKind.EndCap, 180f),
            8 => (TileShapeKind.EndCap, 270f),

            // 2 opposite neighbors (base = N | S)
            5 => (TileShapeKind.Straight, 0f),
            10 => (TileShapeKind.Straight, 90f),

            // 2 adjacent neighbors (base = N | E)
            3 => (TileShapeKind.Corner, 0f),
            6 => (TileShapeKind.Corner, 90f),
            12 => (TileShapeKind.Corner, 180f),
            9 => (TileShapeKind.Corner, 270f),

            // 3 neighbors (base missing W)
            7 => (TileShapeKind.TJunction, 0f),
            14 => (TileShapeKind.TJunction, 90f),
            13 => (TileShapeKind.TJunction, 180f),
            11 => (TileShapeKind.TJunction, 270f),

            // 4 neighbors
            15 => (TileShapeKind.Cross, 0f),

            _ => (TileShapeKind.Isolated, 0f),
        };
    }
}
