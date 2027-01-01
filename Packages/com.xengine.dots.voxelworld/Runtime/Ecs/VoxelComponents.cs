using System;
using XEngine.Ecs;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>ECS component attached to each 16x128x16 loaded voxel column entity.</summary>
public struct VoxelColumnComponent : IComponentData
{
    public int ChunkX;
    public int ChunkZ;
    public int StorageSlot;
    public int MeshSlot;
    public byte LodLevel;
    public byte HasOpaque;
    public byte HasWater;
    public byte Reserved;
}

/// <summary>
/// Shared component grouping chunk-owned dynamic entities (flora, torches, ambient props) by
/// owning column coordinate so unloading a far column destroys only its matching chunk archetypes.
/// </summary>
public struct ChunkOwnerCoord : ISharedComponentData, IEquatable<ChunkOwnerCoord>
{
    public int ChunkX;
    public int ChunkZ;

    public ChunkOwnerCoord(int cx, int cz)
    {
        ChunkX = cx;
        ChunkZ = cz;
    }

    public readonly bool Equals(ChunkOwnerCoord other) => ChunkX == other.ChunkX && ChunkZ == other.ChunkZ;
    public override readonly bool Equals(object? obj) => obj is ChunkOwnerCoord other && Equals(other);
    public override readonly int GetHashCode() => HashCode.Combine(ChunkX, ChunkZ);
    public static bool operator ==(ChunkOwnerCoord a, ChunkOwnerCoord b) => a.Equals(b);
    public static bool operator !=(ChunkOwnerCoord a, ChunkOwnerCoord b) => !a.Equals(b);
}

/// <summary>Preset large-world performance tiers from the DOTS Voxel World plan.</summary>
public enum VoxelWorldTier : byte
{
    PlayableDefault = 0, // R = 12 (400m x 400m)
    LargeWorldStress = 1, // R = 24 (784m x 784m)
    ExtremeFlythrough = 2, // R = 32 (1.04km x 1.04km + LOD1)
}

/// <summary>Streaming &amp; budget configuration for the DOTS voxel world.</summary>
public struct VoxelStreamingSettings
{
    public int ViewDistance;
    public int UnloadHysteresis;
    public int Lod1StartDistance;
    public int MaxGenColumnsPerFrame;
    public int MaxMeshColumnsPerFrame;
    public int MaxUploadsPerFrame;
    public bool CircularRing;

    public static VoxelStreamingSettings ForTier(VoxelWorldTier tier) => tier switch
    {
        VoxelWorldTier.PlayableDefault => new VoxelStreamingSettings
        {
            ViewDistance = 12,
            UnloadHysteresis = 2,
            Lod1StartDistance = 20,
            MaxGenColumnsPerFrame = 8,
            MaxMeshColumnsPerFrame = 8,
            MaxUploadsPerFrame = 1,
            CircularRing = true,
        },
        VoxelWorldTier.LargeWorldStress => new VoxelStreamingSettings
        {
            ViewDistance = 24,
            UnloadHysteresis = 2,
            Lod1StartDistance = 18,
            MaxGenColumnsPerFrame = 32,
            MaxMeshColumnsPerFrame = 24,
            MaxUploadsPerFrame = 2,
            CircularRing = true,
        },
        VoxelWorldTier.ExtremeFlythrough => new VoxelStreamingSettings
        {
            ViewDistance = 32,
            UnloadHysteresis = 2,
            Lod1StartDistance = 18,
            MaxGenColumnsPerFrame = 48,
            MaxMeshColumnsPerFrame = 32,
            MaxUploadsPerFrame = 3,
            CircularRing = true,
        },
        _ => ForTier(VoxelWorldTier.PlayableDefault),
    };
}
