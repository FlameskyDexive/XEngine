using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XEngine.Ecs;

/// <summary>
/// Stable 8-byte entity handle matching a single 64-bit register.
/// Packs a 32-bit slot index with a 24-bit generation version and an 8-bit world tag.
/// <c>default(Entity)</c> is guaranteed to equal <see cref="Null"/> (<c>Version == 0</c>),
/// so zero-initialized unmanaged memory never aliases a valid entity.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 8)]
public readonly struct Entity : IEquatable<Entity>
{
    internal const uint VersionMask = 0x00FFFFFFu;
    internal const int WorldShift = 24;

    public readonly int Index;
    internal readonly uint VersionAndWorld;

    public Entity(int index, int version, ushort worldId = 0)
    {
        if (version <= 0)
        {
            Index = 0;
            VersionAndWorld = 0;
            return;
        }
        Index = index;
        VersionAndWorld = ((uint)(worldId & 0xFF) << WorldShift) | ((uint)version & VersionMask);
    }

    internal Entity(int index, uint versionAndWorld)
    {
        Index = index;
        VersionAndWorld = versionAndWorld;
    }

    public int Version => (int)(VersionAndWorld & VersionMask);
    public int Generation => Version;
    public ushort WorldId => (ushort)(VersionAndWorld >> WorldShift);
    public bool IsNull => VersionAndWorld == 0;
    public static Entity Null => default;

    internal ulong RawValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ((ulong)VersionAndWorld << 32) | (uint)Index;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(Entity other) => Index == other.Index && VersionAndWorld == other.VersionAndWorld;

    public override bool Equals(object? obj) => obj is Entity other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Index, VersionAndWorld);
    public override string ToString() => IsNull ? "Entity.Null" : $"Entity({Index}:{Version}@{WorldId})";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Entity left, Entity right) => left.Equals(right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Entity left, Entity right) => !left.Equals(right);
}

/// <summary>Marker interface for unmanaged per-entity ECS component structs.</summary>
public interface IComponentData { }

/// <summary>Marker interface for unmanaged dynamic buffer elements stored inline in chunks.</summary>
public interface IBufferElementData : IComponentData { }

/// <summary>
/// Marker interface for shared components that partition entities into distinct Archetype/Chunk
/// buckets by value (e.g. RenderMeshDescription / MaterialMeshInfo), eliminating per-frame sorting.
/// </summary>
public interface ISharedComponentData : IComponentData { }

/// <summary>
/// Marker interface for components that can be toggled on/off per entity via 1-bit chunk masks
/// without triggering any structural archetype migration.
/// </summary>
public interface IEnableableComponent : IComponentData { }

/// <summary>
/// Marker interface for cleanup components (e.g. external physics handles) that persist after
/// an entity is destroyed until explicitly removed by the owning cleanup system.
/// </summary>
public interface ICleanupComponentData : IComponentData { }

/// <summary>Marker interface for per-chunk metadata components (e.g. ChunkWorldRenderBounds).</summary>
public interface IChunkComponentData : IComponentData { }

/// <summary>Specifies how many elements of an <see cref="IBufferElementData"/> are stored inline inside the chunk before overflowing.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class InternalBufferCapacityAttribute : Attribute
{
    public InternalBufferCapacityAttribute(int capacity)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public int Capacity { get; }
}
