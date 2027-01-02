using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using XEngine.Collections;
using XEngine.Ecs;
using XEngine.Runtime.Jobs;

namespace XEngine.Ecs.Editor;

public readonly record struct WorldInspectorSnapshot(string Name, int EntityCount, uint GlobalSystemVersion, bool IsCreated)
{
    public int ArchetypeCount { get; init; }
    public int ChunkCount { get; init; }
}
public readonly record struct ChunkInspectorSnapshot(string Archetype, int Sequence, int Count, int Capacity, float Occupancy, Entity[] Entities);
public readonly record struct QueryInspectorSnapshot(int EntityCount, Entity[] Entities);
public readonly record struct EntityInspectorSnapshot(Entity Entity, string[] Components);
public readonly record struct SystemDependencyEdgeSnapshot(string From, string To);
public readonly record struct SystemAccessInspectorSnapshot(string System, bool IsKnown, string[] ReadOnly, string[] ReadWrite);
public readonly record struct SystemBatchInspectorSnapshot(int Index, string[] Systems);
public readonly record struct SystemStateInspectorSnapshot(string System, bool Enabled);
public readonly record struct SystemExecutionInspectorSnapshot(SystemAccessInspectorSnapshot[] Access, SystemBatchInspectorSnapshot[] Batches)
{
    public SystemStateInspectorSnapshot[] Systems { get; init; } = Array.Empty<SystemStateInspectorSnapshot>();
}
public readonly record struct SystemGroupInspectorSnapshot(string Name, SystemExecutionInspectorSnapshot Execution)
{
    public bool Enabled { get; init; } = true;
}

/// <summary>Live 5-tier unmanaged allocator telemetry snapshot for Editor/MCP diagnostics.</summary>
public readonly record struct AllocatorTelemetrySnapshot(
    long TotalActiveAllocations,
    long TempActiveBytes,
    long FrameActiveBytes,
    long TempJobActiveAllocations,
    long TempJobActiveBytes,
    long PersistentActiveAllocations,
    long PersistentActiveBytes,
    long WorldActiveAllocations,
    long WorldActiveBytes);

/// <summary>Live work-stealing <see cref="JobSystem"/> telemetry snapshot for Editor/MCP diagnostics.</summary>
public readonly record struct JobTelemetrySnapshot(
    int WorkerCount,
    int MaxThreadCount,
    long BatchesScheduled,
    long WorkerChunksExecuted,
    long CallerChunksExecuted,
    long StealCount);

/// <summary>Serializable editor/MCP document assembled from one world observation.</summary>
public sealed record WorldInspectorDocument(
    WorldInspectorSnapshot World,
    ChunkInspectorSnapshot[] Chunks,
    SystemExecutionInspectorSnapshot? Execution)
{
    public SystemGroupInspectorSnapshot[] Groups { get; init; } = Array.Empty<SystemGroupInspectorSnapshot>();
    public AllocatorTelemetrySnapshot Allocator { get; init; }
    public JobTelemetrySnapshot Jobs { get; init; }
}

/// <summary>Editor/MCP-safe snapshot provider. It does not retain or mutate a world.</summary>
public static class WorldInspector
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static WorldInspectorSnapshot Capture(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        return new WorldInspectorSnapshot(world.Name, world.EntityManager.EntityCount, world.EntityManager.GlobalSystemVersion, world.IsCreated)
        {
            ArchetypeCount = world.EntityManager.ArchetypeCount,
            ChunkCount = world.EntityManager.ChunkCount,
        };
    }

    public static AllocatorTelemetrySnapshot CaptureAllocatorTelemetry()
        => new(
            TotalActiveAllocations: AllocatorManager.ActiveAllocationCount,
            TempActiveBytes: AllocatorManager.GetActiveBytes(Allocator.Temp),
            FrameActiveBytes: AllocatorManager.GetActiveBytes(Allocator.Frame),
            TempJobActiveAllocations: AllocatorManager.GetActiveAllocationCount(Allocator.TempJob),
            TempJobActiveBytes: AllocatorManager.GetActiveBytes(Allocator.TempJob),
            PersistentActiveAllocations: AllocatorManager.GetActiveAllocationCount(Allocator.Persistent),
            PersistentActiveBytes: AllocatorManager.GetActiveBytes(Allocator.Persistent),
            WorldActiveAllocations: AllocatorManager.GetActiveAllocationCount(Allocator.World),
            WorldActiveBytes: AllocatorManager.GetActiveBytes(Allocator.World));

    public static JobTelemetrySnapshot CaptureJobTelemetry()
        => new(
            WorkerCount: JobSystem.WorkerCount,
            MaxThreadCount: JobSystem.MaxThreadCount,
            BatchesScheduled: JobSystem.BatchesScheduled,
            WorkerChunksExecuted: JobSystem.WorkerChunksExecuted,
            CallerChunksExecuted: JobSystem.CallerChunksExecuted,
            StealCount: JobSystem.StealCount);

    public static ChunkInspectorSnapshot[] CaptureChunks(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var snapshots = new List<ChunkInspectorSnapshot>();
        foreach (Archetype archetype in world.EntityManager.Archetypes)
        foreach (Chunk chunk in archetype.Chunks)
        {
            if (chunk.Count == 0) continue;
            string componentNames = string.Join(",", archetype.Components.Select(static component => component.Type.Name));
            snapshots.Add(new ChunkInspectorSnapshot(componentNames, chunk.Sequence, chunk.Count, chunk.Capacity, chunk.Occupancy, chunk.Entities.ToArray()));
        }
        return snapshots.ToArray();
    }

    public static QueryInspectorSnapshot CaptureQuery(World world, EntityQueryDesc description)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(description);
        Entity[] entities = world.EntityManager.Query(description).ToEntityArray();
        return new QueryInspectorSnapshot(entities.Length, entities);
    }

    /// <summary>Captures the component-type membership of one live entity.</summary>
    public static EntityInspectorSnapshot CaptureEntity(World world, Entity entity)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!world.EntityManager.Exists(entity)) throw new InvalidOperationException($"Entity {entity} does not exist in world {world.Name}.");
        string[] components = world.EntityManager.GetArchetype(entity).Components
            .Select(static component => component.Type.FullName ?? component.Type.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        return new EntityInspectorSnapshot(entity, components);
    }

    public static SystemDependencyEdgeSnapshot[] CaptureSystemDependencies(SystemGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var edges = new List<SystemDependencyEdgeSnapshot>();
        foreach (ISystem system in group.Systems)
        {
            string current = system.GetType().FullName ?? system.GetType().Name;
            foreach (UpdateBeforeAttribute before in system.GetType().GetCustomAttributes<UpdateBeforeAttribute>())
                edges.Add(new SystemDependencyEdgeSnapshot(current, before.SystemType.FullName ?? before.SystemType.Name));
            foreach (UpdateAfterAttribute after in system.GetType().GetCustomAttributes<UpdateAfterAttribute>())
                edges.Add(new SystemDependencyEdgeSnapshot(after.SystemType.FullName ?? after.SystemType.Name, current));
        }
        return edges.ToArray();
    }

    /// <summary>Captures the read/write contracts and conflict-free batches used by Editor/MCP tooling.</summary>
    public static SystemExecutionInspectorSnapshot CaptureSystemExecution(SystemGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        SystemExecutionPlan plan = group.BuildExecutionPlan();
        var access = new List<SystemAccessInspectorSnapshot>(plan.Access.Count);
        foreach (var pair in plan.Access.OrderBy(static pair => pair.Key.FullName, StringComparer.Ordinal))
            access.Add(new SystemAccessInspectorSnapshot(
                pair.Key.FullName ?? pair.Key.Name,
                pair.Value.IsKnown,
                pair.Value.ReadOnly.Select(static type => type.FullName ?? type.Name).ToArray(),
                pair.Value.ReadWrite.Select(static type => type.FullName ?? type.Name).ToArray()));
        var batches = new SystemBatchInspectorSnapshot[plan.Batches.Count];
        for (int i = 0; i < batches.Length; i++)
            batches[i] = new SystemBatchInspectorSnapshot(plan.Batches[i].Index,
                plan.Batches[i].Systems.Select(static system => system.GetType().FullName ?? system.GetType().Name).ToArray());
        SystemStateInspectorSnapshot[] systems = group.Systems
            .Select(system => new SystemStateInspectorSnapshot(system.GetType().FullName ?? system.GetType().Name, group.IsEnabled(system)))
            .OrderBy(static system => system.System, StringComparer.Ordinal)
            .ToArray();
        return new SystemExecutionInspectorSnapshot(access.ToArray(), batches) { Systems = systems };
    }

    /// <summary>Captures a transport-safe document for an editor panel or MCP response.</summary>
    public static WorldInspectorDocument CaptureDocument(World world, SystemGroup? group = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        IReadOnlyList<SystemGroup> worldGroups = world.SystemGroups;
        var groups = new SystemGroupInspectorSnapshot[worldGroups.Count];
        for (int i = 0; i < groups.Length; i++)
            groups[i] = new SystemGroupInspectorSnapshot(worldGroups[i].Name, CaptureSystemExecution(worldGroups[i]))
            {
                Enabled = worldGroups[i].Enabled,
            };
        return new WorldInspectorDocument(Capture(world), CaptureChunks(world),
            group is null ? null : CaptureSystemExecution(group))
        {
            Groups = groups,
            Allocator = CaptureAllocatorTelemetry(),
            Jobs = CaptureJobTelemetry(),
        };
    }

    /// <summary>Serializes a document without retaining a reference to the inspected world.</summary>
    public static string SerializeDocument(WorldInspectorDocument document)
        => JsonSerializer.Serialize(document ?? throw new ArgumentNullException(nameof(document)), JsonOptions);

    public static string SerializeEntity(EntityInspectorSnapshot entity)
        => JsonSerializer.Serialize(entity, JsonOptions);

    public static string SerializeTelemetry()
        => JsonSerializer.Serialize(new { Allocator = CaptureAllocatorTelemetry(), Jobs = CaptureJobTelemetry() }, JsonOptions);
}
