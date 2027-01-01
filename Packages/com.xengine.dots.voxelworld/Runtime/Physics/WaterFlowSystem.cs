using System;
using XEngine.Collections;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Bounded, zero-allocation MC-style fluid flow system operating on unmanaged <see cref="NativeQueue{T}"/>.
/// Water spreads horizontally up to 7 blocks (WaterFlow1..WaterFlow7) and cascades straight down cliffs as
/// continuous waterfalls (WaterFalling); Lava spreads up to 3 blocks. 0 B/frame when fluid is calm!
/// </summary>
public sealed class WaterFlowSystem : IDisposable
{
    private readonly VoxelWorldMap _worldMap;
    private NativeQueue<Int3> _pendingCells;
    private float _tickAccumulator;
    private bool _disposed;

    public float FluidTickIntervalSeconds { get; set; } = 0.12f;
    public int MaxUpdatesPerTick { get; set; } = 192;
    public int PendingCount => _pendingCells.IsCreated ? _pendingCells.Count : 0;

    public WaterFlowSystem(VoxelWorldMap worldMap, int capacity = 2048)
    {
        _worldMap = worldMap ?? throw new ArgumentNullException(nameof(worldMap));
        _pendingCells = new NativeQueue<Int3>(Allocator.Persistent);
    }

    /// <summary>Enqueues a liquid cell and its immediate neighbors for fluid flow propagation.</summary>
    public void EnqueueNeighborhood(Int3 cell)
    {
        if (!_pendingCells.IsCreated) return;
        _pendingCells.Enqueue(cell);
        _pendingCells.Enqueue(new Int3(cell.X + 1, cell.Y, cell.Z));
        _pendingCells.Enqueue(new Int3(cell.X - 1, cell.Y, cell.Z));
        _pendingCells.Enqueue(new Int3(cell.X, cell.Y, cell.Z + 1));
        _pendingCells.Enqueue(new Int3(cell.X, cell.Y, cell.Z - 1));
        _pendingCells.Enqueue(new Int3(cell.X, cell.Y + 1, cell.Z));
        _pendingCells.Enqueue(new Int3(cell.X, cell.Y - 1, cell.Z));
    }

    /// <summary>Advances fluid flow by one frame; 0 B allocated when queue is empty or stepping.</summary>
    public int Update(float dt)
    {
        if (_disposed || !_pendingCells.IsCreated || _pendingCells.Count == 0)
            return 0;

        _tickAccumulator += dt;
        if (_tickAccumulator < FluidTickIntervalSeconds)
            return 0;
        _tickAccumulator = 0f;

        return StepImmediate(MaxUpdatesPerTick);
    }

    /// <summary>Synchronously runs up to <paramref name="maxSteps"/> fluid spread ticks (for benchmarks &amp; landmarks).</summary>
    public int StepImmediate(int maxSteps = 512)
    {
        int processed = 0;
        int placed = 0;

        while (processed < maxSteps && _pendingCells.TryDequeue(out Int3 c))
        {
            processed++;
            if ((uint)c.Y >= VoxelCoords.WorldHeight) continue;

            byte cur = _worldMap.GetVoxel(c.X, c.Y, c.Z);
            if (!VoxelCatalog.IsLiquid(cur)) continue;

            bool isLava = VoxelCatalog.IsLava(cur);
            int level = VoxelCatalog.GetLiquidLevel(cur);
            if (level < 0) continue;

            // 1. Flow downward first (classic MC waterfall priority!)
            if (c.Y > 1)
            {
                byte below = _worldMap.GetVoxel(c.X, c.Y - 1, c.Z);
                if (CanFluidDisplace(below))
                {
                    VoxelId fallBlock = isLava ? VoxelId.LavaFlow1 : VoxelId.WaterFalling;
                    if (_worldMap.TrySetVoxel(c.X, c.Y - 1, c.Z, fallBlock))
                    {
                        _pendingCells.Enqueue(new Int3(c.X, c.Y - 1, c.Z));
                        placed++;
                    }
                    // When falling directly into open air, don't spread sideways from mid-air unless we're a source block.
                    if (level > 0) continue;
                }
                else if (isLava ? VoxelCatalog.IsLava(below) : VoxelCatalog.IsWater(below))
                {
                    // Already flowing into liquid below; only spread sideways if we hit a solid floor or are source
                    if (level == 8) continue;
                }
            }

            // 2. Spread horizontally onto solid support up to max range (Water = 7, Lava = 3)
            int maxHoriz = isLava ? 3 : 7;
            int nextLevel = level == 8 ? 1 : level + 1;
            if (nextLevel > maxHoriz) continue;

            VoxelId nextBlock = isLava
                ? (VoxelId)((int)VoxelId.LavaFlow1 + nextLevel - 1)
                : (VoxelId)((int)VoxelId.WaterFlow1 + nextLevel - 1);

            TrySpreadHorizontal(c.X + 1, c.Y, c.Z, nextBlock, nextLevel, isLava, ref placed);
            TrySpreadHorizontal(c.X - 1, c.Y, c.Z, nextBlock, nextLevel, isLava, ref placed);
            TrySpreadHorizontal(c.X, c.Y, c.Z + 1, nextBlock, nextLevel, isLava, ref placed);
            TrySpreadHorizontal(c.X, c.Y, c.Z - 1, nextBlock, nextLevel, isLava, ref placed);
        }

        return placed;
    }

    private void TrySpreadHorizontal(int wx, int wy, int wz, VoxelId nextBlock, int nextLevel, bool isLava, ref int placed)
    {
        byte existing = _worldMap.GetVoxel(wx, wy, wz);
        if (CanFluidDisplace(existing))
        {
            if (_worldMap.TrySetVoxel(wx, wy, wz, nextBlock))
            {
                _pendingCells.Enqueue(new Int3(wx, wy, wz));
                placed++;
            }
            return;
        }

        // Upgrade weaker flowing liquid of the same type if a stronger source reaches it
        if (isLava ? VoxelCatalog.IsLava(existing) : VoxelCatalog.IsWater(existing))
        {
            int existLevel = VoxelCatalog.GetLiquidLevel(existing);
            if (existLevel > nextLevel && existLevel != 8)
            {
                if (_worldMap.TrySetVoxel(wx, wy, wz, nextBlock))
                {
                    _pendingCells.Enqueue(new Int3(wx, wy, wz));
                    placed++;
                }
            }
        }
    }

    private static bool CanFluidDisplace(byte block)
    {
        if (block == (byte)VoxelId.Air) return true;
        VoxelShape shape = VoxelCatalog.GetShape(block);
        return shape == VoxelShape.CrossFlora; // Flowing water washes away tall grass/flowers just like MC!
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pendingCells.IsCreated) _pendingCells.Dispose();
    }
}
