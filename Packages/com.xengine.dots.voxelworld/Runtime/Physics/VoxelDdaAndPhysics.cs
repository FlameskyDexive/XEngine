using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using XEngine.Ecs;
using XEngine.Ecs.Graphics;
using XEngine.Ecs.Physics;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>Result of a zero-allocation 3D DDA voxel grid raycast.</summary>
public struct VoxelRaycastHit
{
    public Int3 HitCell;
    public Int3 PlacementCell;
    public Int3 FaceNormal;
    public VoxelId Block;
    public float Distance;
}

/// <summary>
/// Allocation-free Amanatides-Woo 3D DDA voxel raycaster operating directly on <see cref="VoxelWorldMapReader"/>.
/// </summary>
public static class VoxelDda
{
    public static bool Raycast(
        in VoxelWorldMapReader map,
        Float3 origin,
        Float3 direction,
        float maxDistance,
        out VoxelRaycastHit hit,
        bool hitNonSolidBreakable = true)
    {
        hit = default;
        float lenSq = direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z;
        if (lenSq < 1e-8f || maxDistance <= 0f) return false;
        float invLen = 1f / MathF.Sqrt(lenSq);
        float dx = direction.X * invLen;
        float dy = direction.Y * invLen;
        float dz = direction.Z * invLen;

        int x = (int)MathF.Floor(origin.X);
        int y = (int)MathF.Floor(origin.Y);
        int z = (int)MathF.Floor(origin.Z);

        int stepX = dx >= 0f ? 1 : -1;
        int stepY = dy >= 0f ? 1 : -1;
        int stepZ = dz >= 0f ? 1 : -1;

        float tDeltaX = MathF.Abs(dx) > 1e-6f ? MathF.Abs(1f / dx) : 1e30f;
        float tDeltaY = MathF.Abs(dy) > 1e-6f ? MathF.Abs(1f / dy) : 1e30f;
        float tDeltaZ = MathF.Abs(dz) > 1e-6f ? MathF.Abs(1f / dz) : 1e30f;

        float nextX = stepX > 0 ? (x + 1f - origin.X) : (origin.X - x);
        float nextY = stepY > 0 ? (y + 1f - origin.Y) : (origin.Y - y);
        float nextZ = stepZ > 0 ? (z + 1f - origin.Z) : (origin.Z - z);

        float tMaxX = MathF.Abs(dx) > 1e-6f ? nextX * tDeltaX : 1e30f;
        float tMaxY = MathF.Abs(dy) > 1e-6f ? nextY * tDeltaY : 1e30f;
        float tMaxZ = MathF.Abs(dz) > 1e-6f ? nextZ * tDeltaZ : 1e30f;

        float t = 0f;
        Int3 normal = default;

        const int maxSteps = 256;
        for (int step = 0; step < maxSteps && t <= maxDistance; step++)
        {
            if ((uint)y < VoxelCoords.WorldHeight)
            {
                byte block = map.GetVoxel(x, y, z);
                if (VoxelCatalog.IsSolid(block) || (hitNonSolidBreakable && VoxelCatalog.IsBreakable(block)))
                {
                    hit = new VoxelRaycastHit
                    {
                        HitCell = new Int3(x, y, z),
                        PlacementCell = new Int3(x + normal.X, y + normal.Y, z + normal.Z),
                        FaceNormal = normal,
                        Block = (VoxelId)block,
                        Distance = t,
                    };
                    return true;
                }
            }

            if (tMaxX < tMaxY)
            {
                if (tMaxX < tMaxZ)
                {
                    x += stepX;
                    t = tMaxX;
                    tMaxX += tDeltaX;
                    normal = new Int3(-stepX, 0, 0);
                }
                else
                {
                    z += stepZ;
                    t = tMaxZ;
                    tMaxZ += tDeltaZ;
                    normal = new Int3(0, 0, -stepZ);
                }
            }
            else
            {
                if (tMaxY < tMaxZ)
                {
                    y += stepY;
                    t = tMaxY;
                    tMaxY += tDeltaY;
                    normal = new Int3(0, -stepY, 0);
                }
                else
                {
                    z += stepZ;
                    t = tMaxZ;
                    tMaxZ += tDeltaZ;
                    normal = new Int3(0, 0, -stepZ);
                }
            }
        }

        return false;
    }
}

/// <summary>
/// Deterministic, zero-mesh-cooking AABB collision solver directly against <see cref="VoxelWorldMapReader"/>.
/// Eliminates MeshCollider cooking hitches for players and thousands of ECS mobs.
/// </summary>
public static class VoxelGridCollision
{
    public static void MoveAndCollide(
        in VoxelWorldMapReader map,
        ref Float3 footPos,
        ref Float3 velocity,
        float halfWidth,
        float height,
        float dt,
        out bool grounded)
    {
        grounded = false;

        // Axis X
        float nx = footPos.X + velocity.X * dt;
        if (!OverlapsSolid(in map, nx, footPos.Y, footPos.Z, halfWidth, height))
            footPos.X = nx;
        else
            velocity.X = 0f;

        // Axis Z
        float nz = footPos.Z + velocity.Z * dt;
        if (!OverlapsSolid(in map, footPos.X, footPos.Y, nz, halfWidth, height))
            footPos.Z = nz;
        else
            velocity.Z = 0f;

        // Axis Y
        float ny = footPos.Y + velocity.Y * dt;
        if (!OverlapsSolid(in map, footPos.X, ny, footPos.Z, halfWidth, height))
        {
            footPos.Y = ny;
        }
        else
        {
            if (velocity.Y < 0f)
            {
                grounded = true;
                footPos.Y = MathF.Floor(ny) + 1.001f;
            }
            velocity.Y = 0f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool OverlapsSolid(in VoxelWorldMapReader map, float fx, float fy, float fz, float halfW, float height)
    {
        int minX = (int)MathF.Floor(fx - halfW);
        int maxX = (int)MathF.Floor(fx + halfW);
        int minY = (int)MathF.Floor(fy);
        int maxY = (int)MathF.Floor(fy + height - 0.01f);
        int minZ = (int)MathF.Floor(fz - halfW);
        int maxZ = (int)MathF.Floor(fz + halfW);

        for (int y = minY; y <= maxY; y++)
            for (int z = minZ; z <= maxZ; z++)
                for (int x = minX; x <= maxX; x++)
                    if (map.IsSolid(x, y, z))
                        return true;
        return false;
    }
}

/// <summary>
/// High-level interactive sandbox controller: DDA digging/placing, gravity sand/gravel collapse cascades,
/// dropped pickup spawning, and TNT crater blasts with near-field Jitter2 rigid-body debris physics.
/// </summary>
public sealed class VoxelEditController
{
    private readonly VoxelWorldMap _worldMap;
    private readonly VoxelEcosystemSpawner _spawner;
    private readonly WaterFlowSystem? _waterFlow;
    private readonly HashSet<long> _registeredStaticFloorKeys = new();

    public VoxelEditController(VoxelWorldMap worldMap, VoxelEcosystemSpawner spawner, WaterFlowSystem? waterFlow = null)
    {
        _worldMap = worldMap ?? throw new ArgumentNullException(nameof(worldMap));
        _spawner = spawner ?? throw new ArgumentNullException(nameof(spawner));
        _waterFlow = waterFlow;
    }

    public int TotalBlocksBroken { get; private set; }
    public int TotalBlocksPlaced { get; private set; }
    public int TotalExplosions { get; private set; }
    public Action<Float3, VoxelId>? OnBlockBroken { get; set; }

    public bool TryBreakBlock(
        EntityManager em,
        Float3 rayOrigin,
        Float3 rayDir,
        float maxDistance,
        out VoxelRaycastHit hit)
    {
        VoxelWorldMapReader reader = _worldMap.AsReader();
        if (!VoxelDda.Raycast(in reader, rayOrigin, rayDir, maxDistance, out hit))
            return false;
        if (!VoxelCatalog.IsBreakable((byte)hit.Block))
            return false;

        if (!_worldMap.TrySetVoxel(hit.HitCell.X, hit.HitCell.Y, hit.HitCell.Z, VoxelId.Air))
            return false;

        TotalBlocksBroken++;
        Float3 center = new(hit.HitCell.X + 0.5f, hit.HitCell.Y + 0.5f, hit.HitCell.Z + 0.5f);
        OnBlockBroken?.Invoke(center, hit.Block);
        _spawner.SpawnDroppedItem(em, center, hit.Block);
        TriggerGravityColumnAbove(em, hit.HitCell.X, hit.HitCell.Y + 1, hit.HitCell.Z);
        _waterFlow?.EnqueueNeighborhood(hit.HitCell);
        return true;
    }

    /// <summary>
    /// Breaks a specific cell after progressive survival mining completes, respecting tool harvest tier rules.
    /// </summary>
    public bool TryBreakCellWithTool(
        EntityManager em,
        Int3 cell,
        VoxelItemId heldTool,
        bool creativeMode,
        out VoxelId brokenBlock,
        out VoxelItemId droppedItem)
    {
        brokenBlock = (VoxelId)_worldMap.GetVoxel(cell.X, cell.Y, cell.Z);
        droppedItem = VoxelItemId.None;
        if (brokenBlock == VoxelId.Air || !VoxelCatalog.IsBreakable((byte)brokenBlock))
            return false;

        if (!_worldMap.TrySetVoxel(cell.X, cell.Y, cell.Z, VoxelId.Air))
            return false;

        // Break upper/lower companion half of 2-block wooden doors cleanly
        if (VoxelCatalog.IsDoor((byte)brokenBlock))
        {
            if (_worldMap.GetVoxel(cell.X, cell.Y + 1, cell.Z) == (byte)brokenBlock)
                _worldMap.TrySetVoxel(cell.X, cell.Y + 1, cell.Z, VoxelId.Air);
            else if (_worldMap.GetVoxel(cell.X, cell.Y - 1, cell.Z) == (byte)brokenBlock)
                _worldMap.TrySetVoxel(cell.X, cell.Y - 1, cell.Z, VoxelId.Air);
        }

        TotalBlocksBroken++;
        Float3 center = new(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f);
        OnBlockBroken?.Invoke(center, brokenBlock);

        uint rng = SimdVoxelNoise.Hash32(cell.X, cell.Y, cell.Z, TotalBlocksBroken + 97);
        droppedItem = VoxelItemCatalog.ResolveBlockDrop(brokenBlock, heldTool, creativeMode, rng);
        if (droppedItem != VoxelItemId.None)
            _spawner.SpawnDroppedItem(em, center, brokenBlock);

        TriggerGravityColumnAbove(em, cell.X, cell.Y + 1, cell.Z);
        _waterFlow?.EnqueueNeighborhood(cell);
        return true;
    }

    public bool TryPlaceBlock(
        EntityManager em,
        Float3 rayOrigin,
        Float3 rayDir,
        VoxelId block,
        float maxDistance,
        Float3 playerFootPos,
        out VoxelRaycastHit hit)
    {
        hit = default;
        if (block == VoxelId.Air) return false;
        VoxelWorldMapReader reader = _worldMap.AsReader();
        if (!VoxelDda.Raycast(in reader, rayOrigin, rayDir, maxDistance, out hit))
            return false;

        // Right-clicking an interactive wooden door toggles it open/closed (including 2-block tall doors)!
        if (VoxelCatalog.IsDoor((byte)hit.Block))
        {
            VoxelId toggled = VoxelCatalog.ToggleDoor(hit.Block);
            _worldMap.TrySetVoxel(hit.HitCell.X, hit.HitCell.Y, hit.HitCell.Z, toggled);
            if (_worldMap.GetVoxel(hit.HitCell.X, hit.HitCell.Y + 1, hit.HitCell.Z) == (byte)hit.Block)
                _worldMap.TrySetVoxel(hit.HitCell.X, hit.HitCell.Y + 1, hit.HitCell.Z, toggled);
            else if (_worldMap.GetVoxel(hit.HitCell.X, hit.HitCell.Y - 1, hit.HitCell.Z) == (byte)hit.Block)
                _worldMap.TrySetVoxel(hit.HitCell.X, hit.HitCell.Y - 1, hit.HitCell.Z, toggled);
            return true;
        }

        Int3 cell = hit.PlacementCell;
        if ((uint)cell.Y >= VoxelCoords.WorldHeight) return false;
        if (_worldMap.IsSolid(cell.X, cell.Y, cell.Z)) return false;

        // Avoid placing a solid block directly inside the player's body AABB.
        if (VoxelCatalog.IsSolid(block) &&
            cell.X + 1 > playerFootPos.X - 0.35f && cell.X < playerFootPos.X + 0.35f &&
            cell.Z + 1 > playerFootPos.Z - 0.35f && cell.Z < playerFootPos.Z + 0.35f &&
            cell.Y + 1 > playerFootPos.Y && cell.Y < playerFootPos.Y + 1.8f)
        {
            return false;
        }

        // Auto-mount wall torches & orient 4-way stairs and wooden doors toward the player!
        VoxelId placed = block;
        if (block == VoxelId.Torch)
        {
            if (hit.FaceNormal.X > 0) placed = VoxelId.TorchWallPosX;
            else if (hit.FaceNormal.X < 0) placed = VoxelId.TorchWallNegX;
            else if (hit.FaceNormal.Z > 0) placed = VoxelId.TorchWallPosZ;
            else if (hit.FaceNormal.Z < 0) placed = VoxelId.TorchWallNegZ;
        }
        else if (block == VoxelId.OakStairs)
        {
            placed = VoxelCatalog.OrientStairs(rayDir);
        }
        else if (block == VoxelId.OakDoorClosedNS)
        {
            placed = VoxelCatalog.OrientDoor(rayDir);
        }

        if (VoxelCatalog.IsGravityBlock((byte)placed) && cell.Y > 1 && !_worldMap.IsSolid(cell.X, cell.Y - 1, cell.Z))
        {
            _spawner.SpawnFallingBlock(em, new Float3(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f), placed);
            TotalBlocksPlaced++;
            return true;
        }

        if (!_worldMap.TrySetVoxel(cell.X, cell.Y, cell.Z, placed))
            return false;

        // Place full 2-block-tall wooden door automatically when space above is empty.
        if (VoxelCatalog.IsDoor((byte)placed) && cell.Y + 1 < VoxelCoords.WorldHeight &&
            _worldMap.GetVoxel(cell.X, cell.Y + 1, cell.Z) == (byte)VoxelId.Air)
        {
            _worldMap.TrySetVoxel(cell.X, cell.Y + 1, cell.Z, placed);
        }

        if (VoxelCatalog.IsLiquid((byte)placed))
            _waterFlow?.EnqueueNeighborhood(cell);

        TotalBlocksPlaced++;
        return true;
    }

    /// <summary>
    /// Carves a spherical blast crater, collapses overhanging gravity blocks, builds lazy near-field
    /// Jitter2 static floor colliders, and launches dynamic Jitter2 debris cubes.
    /// </summary>
    public int TriggerTntExplosion(
        EntityManager em,
        Int3 center,
        float radius = 3.6f,
        int debrisCount = 48)
    {
        int rCeil = (int)MathF.Ceiling(radius);
        float r2 = radius * radius;
        int carved = 0;

        for (int dy = -rCeil; dy <= rCeil; dy++)
        {
            int wy = center.Y + dy;
            if (wy <= 1 || wy >= VoxelCoords.WorldHeight) continue;
            for (int dz = -rCeil; dz <= rCeil; dz++)
            {
                for (int dx = -rCeil; dx <= rCeil; dx++)
                {
                    if (dx * dx + dy * dy + dz * dz > r2) continue;
                    int wx = center.X + dx;
                    int wz = center.Z + dz;
                    byte b = _worldMap.GetVoxel(wx, wy, wz);
                    if (b == (byte)VoxelId.Air || !VoxelCatalog.IsBreakable(b)) continue;
                    if (_worldMap.TrySetVoxel(wx, wy, wz, VoxelId.Air))
                    {
                        carved++;
                        if (_waterFlow != null && (Math.Abs(dx) >= rCeil - 1 || Math.Abs(dz) >= rCeil - 1))
                            _waterFlow.EnqueueNeighborhood(new Int3(wx, wy, wz));
                    }
                }
            }
        }

        // Collapse unsupported Sand/Gravel columns above the crater rim.
        for (int dz = -rCeil; dz <= rCeil; dz++)
            for (int dx = -rCeil; dx <= rCeil; dx++)
                TriggerGravityColumnAbove(em, center.X + dx, center.Y + rCeil, center.Z + dz);

        // Ensure near-field Jitter2 static floor colliders exist around the blast crater so debris bounces realistically!
        EnsureNearFieldJitterGround(em, center, radius: 6);

        // Spawn live Jitter2 rigid-body debris cubes flying radially outward + voxel blast particles.
        Float3 blastPos = new(center.X + 0.5f, center.Y + 0.5f, center.Z + 0.5f);
        OnBlockBroken?.Invoke(blastPos, VoxelId.Cobblestone);
        _spawner.SpawnJitterDebrisBurst(em, blastPos, debrisCount, seed: center.X * 73 + center.Y * 31 + center.Z * 17 + TotalExplosions);
        TotalExplosions++;
        return carved;
    }

    public void TriggerGravityColumnAbove(EntityManager em, int wx, int startY, int wz)
    {
        for (int wy = startY; wy < VoxelCoords.WorldHeight - 1; wy++)
        {
            byte b = _worldMap.GetVoxel(wx, wy, wz);
            if (!VoxelCatalog.IsGravityBlock(b))
            {
                if (wy == startY) continue;
                break;
            }
            if (!_worldMap.IsSolid(wx, wy - 1, wz))
            {
                _worldMap.TrySetVoxel(wx, wy, wz, VoxelId.Air);
                _spawner.SpawnFallingBlock(em, new Float3(wx + 0.5f, wy + 0.5f, wz + 0.5f), (VoxelId)b);
            }
        }
    }

    private void EnsureNearFieldJitterGround(EntityManager em, Int3 center, int radius)
    {
        // Group ground surface into 4x4 static physics floor patches to keep Jitter2 body count tiny & fast.
        int minPx = (center.X - radius) >> 2;
        int maxPx = (center.X + radius) >> 2;
        int minPz = (center.Z - radius) >> 2;
        int maxPz = (center.Z + radius) >> 2;

        for (int pz = minPz; pz <= maxPz; pz++)
        {
            for (int px = minPx; px <= maxPx; px++)
            {
                long key = VoxelCoords.PackColumnKey(px, pz);
                if (!_registeredStaticFloorKeys.Add(key)) continue;

                int sampleX = (px << 2) + 2;
                int sampleZ = (pz << 2) + 2;
                int surfY = _worldMap.GetSurfaceHeight(sampleX, sampleZ);
                if (surfY <= 0) continue;

                Entity patch = em.CreateEntity();
                em.AddComponent(patch, new PhysicsBody
                {
                    Position = new Float3(sampleX, surfY - 0.5f, sampleZ),
                    Rotation = new Float4(0f, 0f, 0f, 1f),
                    Mass = 0f,
                    IsStatic = true,
                });
                em.AddComponent(patch, new PhysicsCollider
                {
                    Shape = PhysicsShapeType.Box,
                    Size = new Float3(4f, 2f, 4f),
                });
                em.AddComponent(patch, new PhysicsMaterial { Friction = 0.7f, Restitution = 0.25f });
            }
        }
    }
}
