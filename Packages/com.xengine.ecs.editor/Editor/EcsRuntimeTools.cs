using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using XEngine.Ai.Server;
using XEngine.Ecs;
using XEngine.Editor.Core;

namespace XEngine.Ecs.Editor;

/// <summary>Live editor/MCP transport for optional ECS worlds.</summary>
[McpServerToolType]
public static class EcsRuntimeTools
{
    [McpServerTool(Name = "runtime_ecs_worlds", UseStructuredContent = true)]
    [Description("Lists live optional ECS worlds with entity, archetype, chunk, and system-version counts.")]
    public static Task<EcsWorldListResult> ListWorlds(MainThreadDispatcher dispatcher)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var worlds = new List<EcsWorldSummary>(World.All.Count);
            for (int i = 0; i < World.All.Count; i++)
            {
                World world = World.All[i];
                worlds.Add(new EcsWorldSummary(world.Name, world.WorldId, world.IsCreated,
                    world.EntityManager.EntityCount, world.EntityManager.ArchetypeCount,
                    world.EntityManager.ChunkCount, world.EntityManager.GlobalSystemVersion));
            }
            return new EcsWorldListResult(worlds, null);
        });

    [McpServerTool(Name = "runtime_ecs_world_snapshot", UseStructuredContent = true)]
    [Description("Captures a transport-safe JSON snapshot of one live ECS world. Use worldName or worldId, or omit both when exactly one world exists.")]
    public static Task<EcsWorldSnapshotResult> Snapshot(
        MainThreadDispatcher dispatcher,
        [Description("Exact ECS world name. Optional when worldId is supplied.")] string? worldName = null,
        [Description("Numeric ECS world id. Optional when worldName is supplied.")] ushort? worldId = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            World? world = ResolveWorld(worldName, worldId, out string? error);
            if (world is null)
                return new EcsWorldSnapshotResult(false, null, null, null, error);

            try
            {
                WorldInspectorDocument document = WorldInspector.CaptureDocument(world);
                return new EcsWorldSnapshotResult(true, world.Name, world.WorldId,
                    WorldInspector.SerializeDocument(document), null);
            }
            catch (Exception ex)
            {
                return new EcsWorldSnapshotResult(false, world.Name, world.WorldId, null, ex.Message);
            }
        });

    [McpServerTool(Name = "runtime_ecs_entity", UseStructuredContent = true)]
    [Description("Captures the component-type membership of one entity in a live optional ECS world.")]
    public static Task<EcsEntitySnapshotResult> EntitySnapshot(
        MainThreadDispatcher dispatcher,
        int entityIndex,
        int entityVersion,
        ushort worldId)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            World? world = World.FindById(worldId);
            if (world is null)
                return new EcsEntitySnapshotResult(false, null, $"ECS world id {worldId} was not found.");
            try
            {
                Entity entity = new(entityIndex, entityVersion, worldId);
                EntityInspectorSnapshot snapshot = WorldInspector.CaptureEntity(world, entity);
                return new EcsEntitySnapshotResult(true, WorldInspector.SerializeEntity(snapshot), null);
            }
            catch (Exception ex)
            {
                return new EcsEntitySnapshotResult(false, null, ex.Message);
            }
        });

    [McpServerTool(Name = "runtime_ecs_telemetry", UseStructuredContent = true)]
    [Description("Returns live 5-tier unmanaged allocator and work-stealing JobSystem telemetry as JSON.")]
    public static Task<EcsTelemetryResult> Telemetry(MainThreadDispatcher dispatcher)
        => dispatcher.InvokeOnMainThreadAsync(() =>
            new EcsTelemetryResult(true, WorldInspector.SerializeTelemetry(), null));

    private static World? ResolveWorld(string? name, ushort? id, out string? error)
    {
        error = null;
        if (id.HasValue)
        {
            for (int i = 0; i < World.All.Count; i++)
                if (World.All[i].WorldId == id.Value) return World.All[i];
            error = $"ECS world id {id.Value} was not found.";
            return null;
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            World? byName = World.Find(name);
            if (byName is not null) return byName;
            error = $"ECS world '{name}' was not found.";
            return null;
        }

        if (World.All.Count == 1) return World.All[0];
        error = World.All.Count == 0
            ? "No live ECS world exists. Install the optional ECS package and create a World first."
            : "Multiple ECS worlds exist. Supply worldName or worldId.";
        return null;
    }

    public sealed record EcsWorldSummary(string Name, ushort WorldId, bool IsCreated,
        int EntityCount, int ArchetypeCount, int ChunkCount, uint GlobalSystemVersion);

    public sealed record EcsWorldListResult(IReadOnlyList<EcsWorldSummary> Worlds, string? Error);

    public sealed record EcsWorldSnapshotResult(bool Succeeded, string? WorldName,
        ushort? WorldId, string? Json, string? Error);

    public sealed record EcsEntitySnapshotResult(bool Succeeded, string? Json, string? Error);

    public sealed record EcsTelemetryResult(bool Succeeded, string? Json, string? Error);
}
