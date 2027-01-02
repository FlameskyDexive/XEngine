using System;
using System.Runtime.CompilerServices;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Bit-shift coordinate helpers for 16x16x16 cubic sub-chunks arranged into 16x128x16 columns.
/// </summary>
public static class VoxelCoords
{
    public const int ChunkSize = 16;
    public const int ChunkShift = 4;
    public const int ChunkMask = ChunkSize - 1;
    public const int ChunkArea = ChunkSize * ChunkSize;            // 256
    public const int SubChunkVoxels = ChunkSize * ChunkSize * ChunkSize; // 4096
    public const int ColumnSubChunks = 8;                           // Y in [0, 127]
    public const int WorldHeight = ColumnSubChunks * ChunkSize;     // 128
    public const int SeaLevel = 46;

    /// <summary>Arithmetic floor division by 16 that handles negative coordinates cleanly.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorDiv16(int worldCoord) => worldCoord >> ChunkShift;

    /// <summary>Positive local coordinate in [0, 15] even for negative world coordinates.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LocalMod16(int worldCoord) => worldCoord & ChunkMask;

    /// <summary>Y-major linear index inside a 16x16x16 sub-chunk: (y &lt;&lt; 8) | (z &lt;&lt; 4) | x.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int VoxelIndex(int lx, int ly, int lz) => (ly << 8) | (lz << 4) | lx;

    /// <summary>Horizontal index inside a 16x16 column slice: (z &lt;&lt; 4) | x.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ColumnIndex2D(int lx, int lz) => (lz << 4) | lx;

    /// <summary>Packs column coordinates (cx, cz) into a collision-free 64-bit hash key.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long PackColumnKey(int cx, int cz) => ((long)cx << 32) | (uint)cz;

    /// <summary>Unpacks a 64-bit column key back into (cx, cz).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UnpackColumnKey(long key, out int cx, out int cz)
    {
        cx = (int)(key >> 32);
        cz = (int)(uint)key;
    }

    /// <summary>Converts floating-point world position to integer voxel cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Int3 WorldToVoxel(Float3 pos)
        => new((int)MathF.Floor(pos.X), (int)MathF.Floor(pos.Y), (int)MathF.Floor(pos.Z));

    /// <summary>Converts floating-point world position to column coordinate.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ColumnCoord WorldToColumn(Float3 pos)
        => new(FloorDiv16((int)MathF.Floor(pos.X)), FloorDiv16((int)MathF.Floor(pos.Z)));

    /// <summary>Packs 4-bit skylight (0..15) and 4-bit blocklight (0..15) into one byte.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte PackLight(int sky, int block)
        => (byte)(((sky & 0x0F) << 4) | (block & 0x0F));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UnpackSkyLight(byte packed) => (packed >> 4) & 0x0F;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UnpackBlockLight(byte packed) => packed & 0x0F;
}

/// <summary>2D integer column coordinate (each column spans 16x128x16 voxels).</summary>
public struct ColumnCoord : IEquatable<ColumnCoord>
{
    public int X;
    public int Z;

    public ColumnCoord(int x, int z)
    {
        X = x;
        Z = z;
    }

    public readonly long Key => VoxelCoords.PackColumnKey(X, Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int DistanceSquaredTo(ColumnCoord other)
    {
        int dx = X - other.X;
        int dz = Z - other.Z;
        return dx * dx + dz * dz;
    }

    public readonly bool Equals(ColumnCoord other) => X == other.X && Z == other.Z;
    public override readonly bool Equals(object? obj) => obj is ColumnCoord other && Equals(other);
    public override readonly int GetHashCode() => HashCode.Combine(X, Z);
    public static bool operator ==(ColumnCoord a, ColumnCoord b) => a.X == b.X && a.Z == b.Z;
    public static bool operator !=(ColumnCoord a, ColumnCoord b) => a.X != b.X || a.Z != b.Z;
    public override readonly string ToString() => $"({X}, {Z})";
}

/// <summary>3D integer 16x16x16 sub-chunk coordinate.</summary>
public struct SubChunkCoord : IEquatable<SubChunkCoord>
{
    public int X;
    public int Y;
    public int Z;

    public SubChunkCoord(int x, int y, int z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public readonly bool Equals(SubChunkCoord other) => X == other.X && Y == other.Y && Z == other.Z;
    public override readonly bool Equals(object? obj) => obj is SubChunkCoord other && Equals(other);
    public override readonly int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override readonly string ToString() => $"({X}, {Y}, {Z})";
}
