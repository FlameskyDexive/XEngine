// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Vector;

namespace XEngine.Tile3D;

/// <summary>Canonical tile shape categories produced by dual-grid or cardinal autotiling.</summary>
public enum TileShapeKind
{
    Empty,
    Full,
    Edge,
    OuterCorner,
    InnerCorner,
    DiagonalSaddle,
    Isolated,
    EndCap,
    Straight,
    Corner,
    TJunction,
    Cross,
}

/// <summary>Boolean operations for combining two occupancy layers.</summary>
public enum GridMergeMode
{
    Union,
    Intersect,
    Subtract,
    Xor,
}

/// <summary>Morphological kernel operation for expanding or shrinking masks.</summary>
public enum MorphologyOperation
{
    Erode,
    Dilate,
}

/// <summary>Cell category filter used by <see cref="Tile3DScatterer"/>.</summary>
public enum ScatterCellFilter
{
    AnyOccupied,
    InteriorOnly,
    BoundaryOnly,
    EmptyOnly,
}

/// <summary>Resolved placement entry produced by autotile classification or prop scattering.</summary>
public readonly struct TilePlacementEntry
{
    public TileShapeKind Shape { get; }
    public int GridX { get; }
    public int GridY { get; }
    public Float3 WorldPosition { get; }
    public float RotationYDegrees { get; }
    public float UniformScale { get; }
    public int VariantIndex { get; }

    public TilePlacementEntry(
        TileShapeKind shape,
        int gridX,
        int gridY,
        Float3 worldPosition,
        float rotationYDegrees,
        float uniformScale = 1f,
        int variantIndex = 0)
    {
        Shape = shape;
        GridX = gridX;
        GridY = gridY;
        WorldPosition = worldPosition;
        RotationYDegrees = rotationYDegrees;
        UniformScale = uniformScale;
        VariantIndex = variantIndex;
    }
}
