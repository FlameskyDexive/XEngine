using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Collections;
using XEngine.Ecs;
using XEngine.Jobs;
using XEngine.Vector;

namespace XEngine.Ecs.Graphics;

/// <summary>
/// Compact 32-byte Unity-DOTS-aligned local transform component (Position + uniform Scale + Rotation quaternion).
/// Packing uniform scale alongside position eliminates separate Translation/Rotation/Scale columns and keeps
/// ~450 entities per 16 KiB ECS chunk. Use <see cref="PostTransformMatrix"/> only for non-uniform scale or shear.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 32)]
public struct LocalTransform : IComponentData
{
    public Float3 Position;
    public float Scale;
    public Float4 Rotation; // (X, Y, Z, W) quaternion

    public static LocalTransform Identity => new()
    {
        Position = Float3.Zero,
        Scale = 1f,
        Rotation = new Float4(0f, 0f, 0f, 1f),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LocalTransform FromPosition(Float3 position) => new()
    {
        Position = position,
        Scale = 1f,
        Rotation = new Float4(0f, 0f, 0f, 1f),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LocalTransform FromPositionRotation(Float3 position, Float4 rotation) => new()
    {
        Position = position,
        Scale = 1f,
        Rotation = rotation,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LocalTransform FromPositionRotationScale(Float3 position, Float4 rotation, float scale) => new()
    {
        Position = position,
        Scale = scale,
        Rotation = rotation,
    };

    /// <summary>Converts this local transform directly into a column-major <see cref="Float4x4"/> TRS matrix.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Float4x4 ToMatrix()
    {
        float s = Scale;
        float qx = Rotation.X;
        float qy = Rotation.Y;
        float qz = Rotation.Z;
        float qw = Rotation.W;
        if (qx == 0f && qy == 0f && qz == 0f && qw == 0f) qw = 1f;

        float xx = qx * qx;
        float yy = qy * qy;
        float zz = qz * qz;
        float xy = qx * qy;
        float wz = qz * qw;
        float xz = qz * qx;
        float wy = qy * qw;
        float yz = qy * qz;
        float wx = qx * qw;

        return new Float4x4(
            new Float4((1f - 2f * (yy + zz)) * s, (2f * (xy + wz)) * s, (2f * (xz - wy)) * s, 0f),
            new Float4((2f * (xy - wz)) * s, (1f - 2f * (zz + xx)) * s, (2f * (yz + wx)) * s, 0f),
            new Float4((2f * (xz + wy)) * s, (2f * (yz - wx)) * s, (1f - 2f * (yy + xx)) * s, 0f),
            new Float4(Position.X, Position.Y, Position.Z, 1f));
    }

    /// <summary>Transforms a local-space point directly by scale, rotation, and translation.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Float3 TransformPoint(Float3 point)
    {
        Float3 scaled = point * Scale;
        float qx = Rotation.X, qy = Rotation.Y, qz = Rotation.Z, qw = Rotation.W;
        if (qx == 0f && qy == 0f && qz == 0f && qw == 0f) qw = 1f;
        float tx = 2f * (qy * scaled.Z - qz * scaled.Y);
        float ty = 2f * (qz * scaled.X - qx * scaled.Z);
        float tz = 2f * (qx * scaled.Y - qy * scaled.X);
        return new Float3(
            Position.X + scaled.X + qw * tx + (qy * tz - qz * ty),
            Position.Y + scaled.Y + qw * ty + (qz * tx - qx * tz),
            Position.Z + scaled.Z + qw * tz + (qx * ty - qy * tx));
    }
}

/// <summary>Optional non-uniform scale / shear post-transform matrix applied after <see cref="LocalTransform"/>.</summary>
public struct PostTransformMatrix : IComponentData
{
    public Float4x4 Value;
}

/// <summary>8-byte parent entity link for hierarchical transform propagation.</summary>
public struct Parent : IComponentData
{
    public Entity Value;
}

/// <summary>Inline child-entity buffer element maintained for top-down hierarchy traversal.</summary>
[InternalBufferCapacity(8)]
public struct Child : IBufferElementData
{
    public Entity Value;
}

/// <summary>
/// Parallel <see cref="IJobChunk"/> that computes <see cref="LocalToWorld"/> matrices for all root entities
/// (entities without a <see cref="Parent"/>). Skips entire 16 KiB chunks in O(1) when neither
/// <see cref="LocalTransform"/> nor <see cref="PostTransformMatrix"/> changed since <see cref="LastSystemVersion"/>.
/// </summary>
public struct ComputeRootLocalToWorldJob : IJobChunk
{
    public ComponentTypeHandle<LocalTransform> LocalTransformHandle;
    public ComponentTypeHandle<PostTransformMatrix> PostTransformHandle;
    public ComponentTypeHandle<LocalToWorld> LocalToWorldHandle;
    public uint LastSystemVersion;
    public bool ForceUpdate;

    public void Execute(Chunk chunk)
    {
        bool hasPost = chunk.Has<PostTransformMatrix>();
        if (!ForceUpdate &&
            !chunk.DidChange(ref LocalTransformHandle, LastSystemVersion) &&
            (!hasPost || !chunk.DidChange(ref PostTransformHandle, LastSystemVersion)))
        {
            return;
        }

        Span<LocalTransform> locals = chunk.GetComponentData(ref LocalTransformHandle);
        Span<LocalToWorld> worlds = chunk.GetComponentData(ref LocalToWorldHandle);
        if (!hasPost)
        {
            for (int i = 0; i < locals.Length; i++)
                worlds[i].Value = locals[i].ToMatrix();
        }
        else
        {
            Span<PostTransformMatrix> posts = chunk.GetComponentData(ref PostTransformHandle);
            for (int i = 0; i < locals.Length; i++)
                worlds[i].Value = locals[i].ToMatrix() * posts[i].Value;
        }
    }
}

/// <summary>
/// High-performance transform hierarchy system:
/// 1. Evaluates all root transforms in parallel across worker threads via <see cref="ComputeRootLocalToWorldJob"/>
///    with O(1) chunk-level <see cref="ChangeVersionUtility"/> skipping.
/// 2. Propagates parent-to-child <see cref="LocalToWorld"/> matrices iteratively (stack-safe, zero recursion,
///    zero steady-state GC allocation).
/// </summary>
public sealed class LocalToWorldSystem : ISystem, ISystemAccess
{
    private EntityQuery? _rootQuery;
    private EntityQuery? _childQuery;
    private EntityManager? _cachedManager;
    private uint _lastSystemVersion;
    private bool _hasRun;

    // Reusable scratch stacks for iterative parent->child propagation (0 B steady state).
    private List<Entity> _frontier = new(64);
    private List<Float4x4> _frontierMatrices = new(64);
    private List<Entity> _nextFrontier = new(64);
    private List<Float4x4> _nextFrontierMatrices = new(64);

    public void DescribeAccess(SystemAccessBuilder builder)
    {
        builder.Read<LocalTransform>()
            .Read<PostTransformMatrix>()
            .Read<Parent>()
            .Read<Child>()
            .Write<LocalToWorld>();
    }

    public void OnCreate(ref SystemState state)
    {
        EnsureQueries(state.EntityManager);
    }

    public void OnUpdate(ref SystemState state)
    {
        EntityManager em = state.EntityManager;
        EnsureQueries(em);

        bool force = !_hasRun;
        uint lastVersion = _lastSystemVersion;

        // Pass 1: Parallel root LocalTransform -> LocalToWorld.
        int rootChunkCount = _rootQuery!.CalculateChunkCount();
        if (rootChunkCount > 0)
        {
            var job = new ComputeRootLocalToWorldJob
            {
                LocalTransformHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: true),
                PostTransformHandle = em.GetComponentTypeHandle<PostTransformMatrix>(isReadOnly: true),
                LocalToWorldHandle = em.GetComponentTypeHandle<LocalToWorld>(isReadOnly: false),
                LastSystemVersion = lastVersion,
                ForceUpdate = force,
            };

            if (rootChunkCount >= 2 && JobScheduler.WorkerCount > 0)
            {
                using NativeArray<Chunk> chunks = _rootQuery.ToArchetypeChunkArray(Allocator.TempJob);
                int batch = Math.Max(1, chunks.Length / (Math.Max(1, JobScheduler.WorkerCount) * 2));
                ChunkJobScheduler.ScheduleParallel(ref job, chunks, chunksPerBatch: batch).Complete();
            }
            else
            {
                foreach (Chunk chunk in _rootQuery.Chunks)
                    job.Execute(chunk);
            }
        }

        // Pass 2: Iterative hierarchy propagation for entities with Parent + LocalTransform + LocalToWorld.
        if (_childQuery!.CalculateEntityCount() > 0)
        {
            PropagateHierarchy(em, lastVersion, force);
        }

        _lastSystemVersion = em.GlobalSystemVersion;
        _hasRun = true;
    }

    private void EnsureQueries(EntityManager em)
    {
        if (ReferenceEquals(_cachedManager, em) && _rootQuery != null && _childQuery != null) return;
        _cachedManager = em;
        _rootQuery = em.Query(new EntityQueryBuilder()
            .WithAll<LocalTransform>()
            .WithAll<LocalToWorld>()
            .WithNone<Parent>()
            .Build()).Inner;
        _childQuery = em.Query(new EntityQueryBuilder()
            .WithAll<Parent>()
            .WithAll<LocalTransform>()
            .WithAll<LocalToWorld>()
            .Build()).Inner;
    }

    private void PropagateHierarchy(EntityManager em, uint lastVersion, bool force)
    {
        var localLookup = em.GetComponentLookup<LocalTransform>(isReadOnly: true);
        var postLookup = em.GetComponentLookup<PostTransformMatrix>(isReadOnly: true);
        var parentLookup = em.GetComponentLookup<Parent>(isReadOnly: true);
        var worldLookup = em.GetComponentLookup<LocalToWorld>(isReadOnly: false);

        // First collect roots that have Child buffers (fast top-down BFS) if Child buffers are used;
        // also handle Parent-only hierarchies (without explicit Child buffers) via bounded parent-chain resolution.
        var childBufferLookup = em.GetBufferLookup<Child>(isReadOnly: true);
        var parentHandle = em.GetComponentTypeHandle<Parent>(isReadOnly: true);
        var localHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: true);
        var postHandle = em.GetComponentTypeHandle<PostTransformMatrix>(isReadOnly: true);
        var worldHandle = em.GetComponentTypeHandle<LocalToWorld>(isReadOnly: false);

        // Seed BFS from root entities that have a Child buffer.
        bool anyChildBuffers = false;
        _frontier.Clear();
        _frontierMatrices.Clear();
        foreach (Chunk chunk in _rootQuery!.Chunks)
        {
            if (!chunk.Has<Child>()) continue;
            anyChildBuffers = true;
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<LocalToWorld> worlds = chunk.GetComponentData(ref worldHandle);
            for (int i = 0; i < entities.Length; i++)
            {
                _frontier.Add(entities[i]);
                _frontierMatrices.Add(worlds[i].Value);
            }
        }

        if (anyChildBuffers)
        {
            int depthGuard = 0;
            while (_frontier.Count > 0 && depthGuard++ < 256)
            {
                _nextFrontier.Clear();
                _nextFrontierMatrices.Clear();
                for (int i = 0; i < _frontier.Count; i++)
                {
                    Entity parent = _frontier[i];
                    Float4x4 parentWorld = _frontierMatrices[i];
                    if (!childBufferLookup.HasBuffer(parent)) continue;
                    DynamicBuffer<Child> children = childBufferLookup[parent];
                    for (int c = 0; c < children.Length; c++)
                    {
                        Entity child = children[c].Value;
                        if (!em.Exists(child) || !localLookup.HasComponent(child) || !worldLookup.HasComponent(child))
                            continue;
                        Float4x4 localMat = localLookup[child].ToMatrix();
                        if (postLookup.HasComponent(child))
                            localMat = localMat * postLookup[child].Value;
                        Float4x4 childWorld = parentWorld * localMat;
                        worldLookup[child] = new LocalToWorld { Value = childWorld };
                        if (childBufferLookup.HasBuffer(child))
                        {
                            _nextFrontier.Add(child);
                            _nextFrontierMatrices.Add(childWorld);
                        }
                    }
                }
                (_frontier, _nextFrontier) = (_nextFrontier, _frontier);
                (_frontierMatrices, _nextFrontierMatrices) = (_nextFrontierMatrices, _frontierMatrices);
            }
            return;
        }

        // Fallback for hierarchies linked solely via Parent component (without Child buffers).
        foreach (Chunk chunk in _childQuery!.Chunks)
        {
            bool hasPost = chunk.Has<PostTransformMatrix>();
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<Parent> parents = chunk.GetComponentData(ref parentHandle);
            Span<LocalTransform> locals = chunk.GetComponentData(ref localHandle);
            Span<LocalToWorld> worlds = chunk.GetComponentData(ref worldHandle);
            Span<PostTransformMatrix> posts = hasPost ? chunk.GetComponentData(ref postHandle) : Span<PostTransformMatrix>.Empty;

            for (int i = 0; i < entities.Length; i++)
            {
                Float4x4 mat = locals[i].ToMatrix();
                if (hasPost) mat = mat * posts[i].Value;

                Entity ancestor = parents[i].Value;
                int guard = 0;
                while (ancestor != Entity.Null && em.Exists(ancestor) && guard++ < 64)
                {
                    if (!parentLookup.HasComponent(ancestor))
                    {
                        if (worldLookup.HasComponent(ancestor))
                            mat = worldLookup[ancestor].Value * mat;
                        else if (localLookup.HasComponent(ancestor))
                            mat = localLookup[ancestor].ToMatrix() * mat;
                        break;
                    }
                    Float4x4 pLocal = localLookup.HasComponent(ancestor)
                        ? localLookup[ancestor].ToMatrix()
                        : Float4x4.Identity;
                    if (postLookup.HasComponent(ancestor))
                        pLocal = pLocal * postLookup[ancestor].Value;
                    mat = pLocal * mat;
                    ancestor = parentLookup[ancestor].Value;
                }

                worlds[i].Value = mat;
            }
        }
    }
}
