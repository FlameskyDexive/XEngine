using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Threading;
using XEngine.Jobs;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Pass 1 (per-column parallel): computes vertical skylight propagation (respecting glass/flora/leaves/water
/// opacities) and local 3D BFS for skylight + all emissive blocklight sources (Torch, Lantern, Campfire,
/// Glowstone, Lava, Lit Furnace, glowing ores). Fast-skips uniform sky sub-chunks &amp; empty blocklight BFS,
/// uses zero-bounds-check POH LUT pointers and 32-wide AVX2 SIMD light-slab packing.
/// 100% unmanaged, 0 B GC.
/// </summary>
public unsafe struct ChunkLightJob : IJobParallelFor
{
    public VoxelColumnStorage** ColumnSlots;
    public int Count;
    public VoxelSlabPoolHandle Slabs;

    public void Execute(int index)
    {
        if ((uint)index >= (uint)Count) return;
        VoxelColumnStorage* col = ColumnSlots[index];
        if (col == null) return;

        // 1. Find highest non-air sub-chunk: everything strictly above is 100% uniform skylight 0xF0!
        int topNonAirSy = -1;
        for (int sy = VoxelCoords.ColumnSubChunks - 1; sy >= 0; sy--)
        {
            if (!col->IsSubChunkEmptyAir(sy))
            {
                topNonAirSy = sy;
                break;
            }
            if (col->LightSlabIds[sy] >= 0)
            {
                Slabs.ReleaseLightSlab(col->LightSlabIds[sy]);
                col->LightSlabIds[sy] = -1;
            }
            col->UniformLight[sy] = 0xF0;
        }

        if (topNonAirSy < 0)
        {
            col->LightDirty = 0;
            if (col->State < ColumnGenState.Lit) col->State = ColumnGenState.Lit;
            return;
        }

        int activeHeight = (topNonAirSy + 1) << 4;
        int activeVoxels = activeHeight * VoxelCoords.ChunkArea;

        byte* skyMap = stackalloc byte[activeVoxels];
        byte* blkMap = stackalloc byte[activeVoxels];
        Unsafe.InitBlock(skyMap, 0, (uint)activeVoxels);
        Unsafe.InitBlock(blkMap, 0, (uint)activeVoxels);

        byte** blockSlabs = stackalloc byte*[VoxelCoords.ColumnSubChunks];
        for (int sy = 0; sy <= topNonAirSy; sy++)
        {
            int sid = col->BlockSlabIds[sy];
            blockSlabs[sy] = sid >= 0 ? Slabs.GetBlockSlabPtr(sid) : null;
        }

        byte* opacityPtr = VoxelCatalog.OpacityPtr;
        byte* emissionPtr = VoxelCatalog.EmissionPtr;
        byte* uniBlocks = col->UniformBlock;

        const int queueCap = 8192;
        const int queueMask = queueCap - 1;
        ushort* skyQ = stackalloc ushort[queueCap];
        ushort* blkQ = stackalloc ushort[queueCap];
        int skyHead = 0, skyTail = 0;
        int blkHead = 0, blkTail = 0;

        int minSkySeedY = activeHeight;
        int maxSkySeedY = 0;

        // Pass 1: Vertical skylight column scan + emissive light seed collection
        // Traverse per sub-chunk slab from top down so blockSlabs[sy] stays hoisted out of the 16-voxel inner loop!
        for (int lz = 0; lz < VoxelCoords.ChunkSize; lz++)
        {
            for (int lx = 0; lx < VoxelCoords.ChunkSize; lx++)
            {
                int xz = (lz << 4) | lx;
                int sky = 15;

                for (int sy = topNonAirSy; sy >= 0; sy--)
                {
                    byte* bSlab = blockSlabs[sy];
                    int yBase = sy << 4;

                    if (bSlab == null)
                    {
                        byte block = uniBlocks[sy];
                        byte emit = emissionPtr[block];
                        byte opacity = opacityPtr[block];

                        if (emit == 0 && opacity == 0)
                        {
                            // Pure transparent uniform sub-chunk (e.g. Air): write sky directly
                            for (int ly = 15; ly >= 0; ly--)
                                skyMap[((yBase | ly) << 8) | xz] = (byte)sky;
                        }
                        else if (emit == 0 && opacity >= 15)
                        {
                            if (sky > 0)
                            {
                                int topY = yBase + 15;
                                if (topY < minSkySeedY) minSkySeedY = topY;
                                if (topY > maxSkySeedY) maxSkySeedY = topY;
                                sky = 0;
                            }
                            // skyMap is already zero-initialized!
                        }
                        else
                        {
                            for (int ly = 15; ly >= 0; ly--)
                            {
                                int wy = yBase | ly;
                                int cell = (wy << 8) | xz;
                                if (emit > 0)
                                {
                                    blkMap[cell] = emit;
                                    int nt = (blkTail + 1) & queueMask;
                                    if (nt != blkHead) { blkQ[blkTail] = (ushort)cell; blkTail = nt; }
                                }
                                if (opacity == 0) skyMap[cell] = (byte)sky;
                                else if (opacity < 15)
                                {
                                    sky = Math.Max(0, sky - opacity);
                                    skyMap[cell] = (byte)sky;
                                    if (wy < minSkySeedY) minSkySeedY = wy;
                                    if (wy > maxSkySeedY) maxSkySeedY = wy;
                                }
                                else
                                {
                                    if (sky > 0)
                                    {
                                        if (wy < minSkySeedY) minSkySeedY = wy;
                                        if (wy > maxSkySeedY) maxSkySeedY = wy;
                                    }
                                    sky = 0;
                                }
                            }
                        }
                        continue;
                    }

                    for (int ly = 15; ly >= 0; ly--)
                    {
                        byte block = bSlab[(ly << 8) | xz];
                        int wy = yBase | ly;
                        int cell = (wy << 8) | xz;

                        byte emit = emissionPtr[block];
                        if (emit > 0)
                        {
                            blkMap[cell] = emit;
                            int nextTail = (blkTail + 1) & queueMask;
                            if (nextTail != blkHead)
                            {
                                blkQ[blkTail] = (ushort)cell;
                                blkTail = nextTail;
                            }
                        }

                        byte opacity = opacityPtr[block];
                        if (opacity == 0)
                        {
                            skyMap[cell] = (byte)sky;
                        }
                        else if (opacity < 15)
                        {
                            sky = Math.Max(0, sky - opacity);
                            skyMap[cell] = (byte)sky;
                            if (wy < minSkySeedY) minSkySeedY = wy;
                            if (wy > maxSkySeedY) maxSkySeedY = wy;
                        }
                        else
                        {
                            if (sky > 0)
                            {
                                if (wy < minSkySeedY) minSkySeedY = wy;
                                if (wy > maxSkySeedY) maxSkySeedY = wy;
                            }
                            sky = 0;
                        }
                    }
                }
            }
        }

        // Seed skylight horizontal BFS ONLY in the active surface/canopy/overhang vertical band!
        int seedLow = Math.Max(1, minSkySeedY - 2);
        int seedHigh = Math.Min(activeHeight - 1, maxSkySeedY + 1);
        for (int wy = seedLow; wy <= seedHigh; wy++)
        {
            int sy = wy >> 4;
            byte* bSlab = blockSlabs[sy];
            int localYOff = (wy & 15) << 8;
            byte uniOp = bSlab == null ? opacityPtr[uniBlocks[sy]] : (byte)0;
            int yBase = wy << 8;

            for (int lz = 0; lz < VoxelCoords.ChunkSize; lz++)
            {
                int zOff = lz << 4;
                for (int lx = 0; lx < VoxelCoords.ChunkSize; lx++)
                {
                    int cell = yBase | zOff | lx;
                    byte s = skyMap[cell];
                    if (s <= 1) continue;

                    int xz = zOff | lx;
                    bool seedIt =
                        (lx > 0 && skyMap[cell - 1] + 1 < s && (bSlab == null ? uniOp : opacityPtr[bSlab[localYOff | (xz - 1)]]) < 15) ||
                        (lx < 15 && skyMap[cell + 1] + 1 < s && (bSlab == null ? uniOp : opacityPtr[bSlab[localYOff | (xz + 1)]]) < 15) ||
                        (lz > 0 && skyMap[cell - 16] + 1 < s && (bSlab == null ? uniOp : opacityPtr[bSlab[localYOff | (xz - 16)]]) < 15) ||
                        (lz < 15 && skyMap[cell + 16] + 1 < s && (bSlab == null ? uniOp : opacityPtr[bSlab[localYOff | (xz + 16)]]) < 15);

                    if (seedIt)
                    {
                        int nextTail = (skyTail + 1) & queueMask;
                        if (nextTail != skyHead)
                        {
                            skyQ[skyTail] = (ushort)cell;
                            skyTail = nextTail;
                        }
                    }
                }
            }
        }

        if (skyTail != 0)
            PropagateBfs(uniBlocks, blockSlabs, opacityPtr, skyMap, activeHeight, skyQ, ref skyHead, ref skyTail, queueMask);
        bool hasBlk = blkTail != 0;
        if (hasBlk)
            PropagateBfs(uniBlocks, blockSlabs, opacityPtr, blkMap, activeHeight, blkQ, ref blkHead, ref blkTail, queueMask);

        WritePackedLightSlabs(col, Slabs, skyMap, blkMap, topNonAirSy, hasBlk);

        col->LightDirty = 0;
        if (col->State < ColumnGenState.Lit)
            col->State = ColumnGenState.Lit;
    }

    internal static void PropagateBfs(
        byte* uniBlocks,
        byte** blockSlabs,
        byte* opacityPtr,
        byte* lightMap,
        int activeHeight,
        ushort* queue,
        ref int head,
        ref int tail,
        int mask)
    {
        int maxY = activeHeight - 1;
        while (head != tail)
        {
            int cell = queue[head];
            head = (head + 1) & mask;

            int level = lightMap[cell];
            if (level <= 1) continue;

            int lx = cell & 15;
            int lz = (cell >> 4) & 15;
            int wy = cell >> 8;
            int sy = wy >> 4;
            byte* curSlab = blockSlabs[sy];
            int localYOff = (wy & 15) << 8;
            int xz = cell & 255;

            if (lx > 0) TrySpreadSameY(uniBlocks[sy], curSlab, opacityPtr, lightMap, queue, ref head, ref tail, mask, localYOff, xz - 1, cell - 1, level);
            if (lx < 15) TrySpreadSameY(uniBlocks[sy], curSlab, opacityPtr, lightMap, queue, ref head, ref tail, mask, localYOff, xz + 1, cell + 1, level);
            if (lz > 0) TrySpreadSameY(uniBlocks[sy], curSlab, opacityPtr, lightMap, queue, ref head, ref tail, mask, localYOff, xz - 16, cell - 16, level);
            if (lz < 15) TrySpreadSameY(uniBlocks[sy], curSlab, opacityPtr, lightMap, queue, ref head, ref tail, mask, localYOff, xz + 16, cell + 16, level);
            if (wy > 0) TrySpreadVertical(uniBlocks, blockSlabs, opacityPtr, lightMap, queue, ref head, ref tail, mask, wy - 1, xz, cell - 256, level);
            if (wy < maxY) TrySpreadVertical(uniBlocks, blockSlabs, opacityPtr, lightMap, queue, ref head, ref tail, mask, wy + 1, xz, cell + 256, level);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TrySpreadSameY(
        byte uniBlock,
        byte* slab,
        byte* opacityPtr,
        byte* lightMap,
        ushort* queue,
        ref int head,
        ref int tail,
        int mask,
        int localYOff,
        int nxz,
        int nCell,
        int sourceLevel)
    {
        byte block = slab == null ? uniBlock : slab[localYOff | nxz];
        byte op = opacityPtr[block];
        if (op >= 15) return;
        int nextLevel = sourceLevel - (op > 0 ? op : 1);
        if (nextLevel <= lightMap[nCell]) return;

        lightMap[nCell] = (byte)nextLevel;
        int nextTail = (tail + 1) & mask;
        if (nextTail != head)
        {
            queue[tail] = (ushort)nCell;
            tail = nextTail;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TrySpreadVertical(
        byte* uniBlocks,
        byte** blockSlabs,
        byte* opacityPtr,
        byte* lightMap,
        ushort* queue,
        ref int head,
        ref int tail,
        int mask,
        int nwy,
        int xz,
        int nCell,
        int sourceLevel)
    {
        int nsy = nwy >> 4;
        byte* slab = blockSlabs[nsy];
        byte block = slab == null ? uniBlocks[nsy] : slab[((nwy & 15) << 8) | xz];
        byte op = opacityPtr[block];
        if (op >= 15) return;
        int nextLevel = sourceLevel - (op > 0 ? op : 1);
        if (nextLevel <= lightMap[nCell]) return;

        lightMap[nCell] = (byte)nextLevel;
        int nextTail = (tail + 1) & mask;
        if (nextTail != head)
        {
            queue[tail] = (ushort)nCell;
            tail = nextTail;
        }
    }

    internal static void WritePackedLightSlabs(
        VoxelColumnStorage* col,
        VoxelSlabPoolHandle slabs,
        byte* skyMap,
        byte* blkMap,
        int maxSy,
        bool hasBlk,
        byte* outChangedMask = null)
    {
        byte changed = 0;
        bool trackDiff = outChangedMask != null;
        Vector256<byte> maskHi = Vector256.Create((byte)0xF0);
        Vector256<byte> maskLo = Vector256.Create((byte)0x0F);

        for (int sy = 0; sy <= maxSy; sy++)
        {
            int offset = sy << 12; // sy * 4096
            byte* srcSky = skyMap + offset;
            byte* srcBlk = blkMap + offset;

            byte firstSky = srcSky[0];
            byte firstBlk = hasBlk ? (byte)(srcBlk[0] & 0x0F) : (byte)0;
            byte firstPacked = (byte)((firstSky << 4) | firstBlk);
            bool uniform = true;

            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<byte> vFirstSky = Vector256.Create(firstSky);
                if (!hasBlk)
                {
                    for (int i = 0; i < VoxelCoords.SubChunkVoxels; i += 32)
                    {
                        if (!Vector256.EqualsAll(Vector256.Load(srcSky + i), vFirstSky))
                        {
                            uniform = false;
                            break;
                        }
                    }
                }
                else
                {
                    Vector256<byte> vFirstBlk = Vector256.Create(firstBlk);
                    for (int i = 0; i < VoxelCoords.SubChunkVoxels; i += 32)
                    {
                        if (!Vector256.EqualsAll(Vector256.Load(srcSky + i), vFirstSky) ||
                            !Vector256.EqualsAll(Vector256.BitwiseAnd(Vector256.Load(srcBlk + i), maskLo), vFirstBlk))
                        {
                            uniform = false;
                            break;
                        }
                    }
                }
            }
            else
            {
                for (int i = 1; i < VoxelCoords.SubChunkVoxels; i++)
                {
                    byte p = hasBlk ? (byte)((srcSky[i] << 4) | (srcBlk[i] & 0x0F)) : (byte)(srcSky[i] << 4);
                    if (p != firstPacked) { uniform = false; break; }
                }
            }

            if (uniform)
            {
                if (col->LightSlabIds[sy] >= 0)
                {
                    slabs.ReleaseLightSlab(col->LightSlabIds[sy]);
                    col->LightSlabIds[sy] = -1;
                    changed |= (byte)(1 << sy);
                }
                else if (col->UniformLight[sy] != firstPacked)
                {
                    changed |= (byte)(1 << sy);
                }
                col->UniformLight[sy] = firstPacked;
            }
            else
            {
                int lSlabId = col->LightSlabIds[sy];
                bool newlyAcquired = false;
                if (lSlabId < 0)
                {
                    lSlabId = slabs.AcquireLightSlab(0, initializeMemory: false);
                    col->LightSlabIds[sy] = lSlabId;
                    changed |= (byte)(1 << sy);
                    newlyAcquired = true;
                }
                byte* dst = slabs.GetLightSlabPtr(lSlabId);
                bool needDiffCheck = trackDiff && !newlyAcquired;

                if (Vector256.IsHardwareAccelerated)
                {
                    Vector256<byte> diffAcc = Vector256<byte>.Zero;
                    if (!hasBlk)
                    {
                        for (int i = 0; i < VoxelCoords.SubChunkVoxels; i += 32)
                        {
                            Vector256<byte> s = Vector256.Load(srcSky + i);
                            Vector256<byte> nv = Vector256.BitwiseAnd(Vector256.ShiftLeft(s.AsUInt16(), 4).AsByte(), maskHi);
                            if (needDiffCheck)
                                diffAcc = Vector256.BitwiseOr(diffAcc, Vector256.Xor(Vector256.Load(dst + i), nv));
                            Vector256.Store(nv, dst + i);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < VoxelCoords.SubChunkVoxels; i += 32)
                        {
                            Vector256<byte> s = Vector256.Load(srcSky + i);
                            Vector256<byte> b = Vector256.Load(srcBlk + i);
                            Vector256<byte> nv = Vector256.BitwiseOr(
                                Vector256.BitwiseAnd(Vector256.ShiftLeft(s.AsUInt16(), 4).AsByte(), maskHi),
                                Vector256.BitwiseAnd(b, maskLo));
                            if (needDiffCheck)
                                diffAcc = Vector256.BitwiseOr(diffAcc, Vector256.Xor(Vector256.Load(dst + i), nv));
                            Vector256.Store(nv, dst + i);
                        }
                    }
                    if (needDiffCheck && diffAcc != Vector256<byte>.Zero)
                        changed |= (byte)(1 << sy);
                }
                else if (!hasBlk)
                {
                    for (int i = 0; i < VoxelCoords.SubChunkVoxels; i++)
                    {
                        byte nv = (byte)(srcSky[i] << 4);
                        if (needDiffCheck && dst[i] != nv) changed |= (byte)(1 << sy);
                        dst[i] = nv;
                    }
                }
                else
                {
                    for (int i = 0; i < VoxelCoords.SubChunkVoxels; i++)
                    {
                        byte nv = (byte)((srcSky[i] << 4) | (srcBlk[i] & 0x0F));
                        if (needDiffCheck && dst[i] != nv) changed |= (byte)(1 << sy);
                        dst[i] = nv;
                    }
                }
            }
        }
        if (outChangedMask != null) *outChangedMask = changed;
    }
}

/// <summary>
/// Pass 2 (cross-chunk border flood): seamlessly bleeds skylight and warm Torch/Lantern/Campfire/Glowstone/Lava
/// blocklight across ±X and ±Z column boundaries so light pools never clip at 16-block chunk borders!
/// Fast sub-chunk uniform early-out + zero 64 KiB stack allocation on the fast path when no border light enters.
/// 100% unmanaged, 0 B GC.
/// </summary>
public unsafe struct CrossChunkLightJob : IJobParallelFor
{
    public VoxelColumnStorage** ColumnSlots;
    public int Count;
    public VoxelWorldMapReader WorldMap;
    public VoxelSlabPoolHandle Slabs;
    public byte* ChangedFlags;
    public int* TotalChanged;

    public void Execute(int index)
    {
        if ((uint)index >= (uint)Count) return;
        VoxelColumnStorage* col = ColumnSlots[index];
        if (col == null) return;
        if (ChangedFlags != null) ChangedFlags[index] = 0;

        int cx = col->ChunkX;
        int cz = col->ChunkZ;

        VoxelColumnStorage* colNegX = null;
        VoxelColumnStorage* colPosX = null;
        VoxelColumnStorage* colNegZ = null;
        VoxelColumnStorage* colPosZ = null;
        bool hasNegX = WorldMap.TryGetColumnPtr(cx - 1, cz, out colNegX);
        bool hasPosX = WorldMap.TryGetColumnPtr(cx + 1, cz, out colPosX);
        bool hasNegZ = WorldMap.TryGetColumnPtr(cx, cz - 1, out colNegZ);
        bool hasPosZ = WorldMap.TryGetColumnPtr(cx, cz + 1, out colPosZ);
        if (!hasNegX && !hasPosX && !hasNegZ && !hasPosZ) return;

        byte* flagsPtr = VoxelCatalog.FlagsPtr;
        byte* opacityPtr = VoxelCatalog.OpacityPtr;
        byte candidateSubMask = 0;
        byte** blockSlabs = stackalloc byte*[VoxelCoords.ColumnSubChunks];
        for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
        {
            int sid = col->BlockSlabIds[sy];
            blockSlabs[sy] = sid >= 0 ? Slabs.GetBlockSlabPtr(sid) : null;
            if (sid < 0 && (flagsPtr[col->UniformBlock[sy]] & VoxelCatalog.FlagOpaque) != 0)
                continue;

            if ((hasNegX && MayReceiveFromNeighbor(col, colNegX, sy)) ||
                (hasPosX && MayReceiveFromNeighbor(col, colPosX, sy)) ||
                (hasNegZ && MayReceiveFromNeighbor(col, colNegZ, sy)) ||
                (hasPosZ && MayReceiveFromNeighbor(col, colPosZ, sy)))
            {
                candidateSubMask |= (byte)(1 << sy);
            }
        }

        if (candidateSubMask == 0) return;

        if (!HasAnyBorderInflow(col, blockSlabs, opacityPtr, colNegX, colPosX, colNegZ, colPosZ, candidateSubMask))
            return;

        if (ApplyCrossChunkFlood(col, blockSlabs, opacityPtr, colNegX, colPosX, colNegZ, colPosZ, candidateSubMask))
        {
            if (ChangedFlags != null) ChangedFlags[index] = 1;
            if (TotalChanged != null) Interlocked.Increment(ref *TotalChanged);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MayReceiveFromNeighbor(VoxelColumnStorage* col, VoxelColumnStorage* neighbor, int sy)
    {
        int nL = neighbor->LightSlabIds[sy];
        int cL = col->LightSlabIds[sy];
        if (nL < 0)
        {
            byte nUni = neighbor->UniformLight[sy];
            if (nUni == 0x00) return false;
            if (cL < 0 && col->UniformLight[sy] == nUni) return false;
            if (cL < 0 && (col->UniformLight[sy] >> 4) >= (nUni >> 4) && (col->UniformLight[sy] & 0x0F) >= (nUni & 0x0F))
                return false;
        }
        return true;
    }

    private bool HasAnyBorderInflow(
        VoxelColumnStorage* col,
        byte** blockSlabs,
        byte* opacityPtr,
        VoxelColumnStorage* colNegX,
        VoxelColumnStorage* colPosX,
        VoxelColumnStorage* colNegZ,
        VoxelColumnStorage* colPosZ,
        byte candidateSubMask)
    {
        for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
        {
            if ((candidateSubMask & (1 << sy)) == 0) continue;
            if (colNegX != null && MayReceiveFromNeighbor(col, colNegX, sy) && StripHasInflow(col, colNegX, blockSlabs, opacityPtr, sy, 0, 15, xAxis: true)) return true;
            if (colPosX != null && MayReceiveFromNeighbor(col, colPosX, sy) && StripHasInflow(col, colPosX, blockSlabs, opacityPtr, sy, 15, 0, xAxis: true)) return true;
            if (colNegZ != null && MayReceiveFromNeighbor(col, colNegZ, sy) && StripHasInflow(col, colNegZ, blockSlabs, opacityPtr, sy, 0, 15, xAxis: false)) return true;
            if (colPosZ != null && MayReceiveFromNeighbor(col, colPosZ, sy) && StripHasInflow(col, colPosZ, blockSlabs, opacityPtr, sy, 15, 0, xAxis: false)) return true;
        }
        return false;
    }

    private bool StripHasInflow(
        VoxelColumnStorage* col, VoxelColumnStorage* neighbor, byte** blockSlabs, byte* opacityPtr,
        int sy, int localFixed, int neighborFixed, bool xAxis)
    {
        int nLId = neighbor->LightSlabIds[sy];
        byte* nLSlab = nLId >= 0 ? WorldMap.GetLightSlabPtr(nLId) : null;
        byte nUniL = neighbor->UniformLight[sy];

        int cLId = col->LightSlabIds[sy];
        byte* cLSlab = cLId >= 0 ? Slabs.GetLightSlabPtr(cLId) : null;
        byte cUniL = col->UniformLight[sy];

        byte* bSlab = blockSlabs[sy];
        byte uniB = col->UniformBlock[sy];

        for (int ly = 0; ly < 16; ly++)
        {
            int yOff = ly << 8;
            for (int i = 0; i < 16; i++)
            {
                int localXz = xAxis ? ((i << 4) | localFixed) : ((localFixed << 4) | i);
                int neighXz = xAxis ? ((i << 4) | neighborFixed) : ((neighborFixed << 4) | i);

                byte nPacked = nLSlab != null ? nLSlab[yOff | neighXz] : nUniL;
                int nSky = nPacked >> 4;
                int nBlk = nPacked & 0x0F;
                if (nSky <= 1 && nBlk <= 1) continue;

                byte block = bSlab != null ? bSlab[yOff | localXz] : uniB;
                byte op = opacityPtr[block];
                if (op >= 15) continue;
                int atten = op > 0 ? op : 1;

                byte cPacked = cLSlab != null ? cLSlab[yOff | localXz] : cUniL;
                if (nSky - atten > (cPacked >> 4) || nBlk - atten > (cPacked & 0x0F))
                    return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ApplyCrossChunkFlood(
        VoxelColumnStorage* col,
        byte** blockSlabs,
        byte* opacityPtr,
        VoxelColumnStorage* colNegX,
        VoxelColumnStorage* colPosX,
        VoxelColumnStorage* colNegZ,
        VoxelColumnStorage* colPosZ,
        byte candidateSubMask)
    {
        int topSy = 7;
        while (topSy > 0 && col->IsSubChunkEmptyAir(topSy) && (candidateSubMask & (1 << topSy)) == 0)
            topSy--;

        int activeHeight = (topSy + 1) << 4;
        int activeVoxels = activeHeight * VoxelCoords.ChunkArea;

        byte* skyMap = stackalloc byte[activeVoxels];
        byte* blkMap = stackalloc byte[activeVoxels];
        UnpackColumnLight(col, skyMap, blkMap, topSy);

        const int queueCap = 8192;
        const int queueMask = queueCap - 1;
        ushort* skyQ = stackalloc ushort[queueCap];
        ushort* blkQ = stackalloc ushort[queueCap];
        int skyHead = 0, skyTail = 0;
        int blkHead = 0, blkTail = 0;
        bool anyChange = false;

        for (int sy = 0; sy <= topSy; sy++)
        {
            if ((candidateSubMask & (1 << sy)) == 0) continue;
            if (colNegX != null && MayReceiveFromNeighbor(col, colNegX, sy))
                SeedBorderStrip(col, colNegX, blockSlabs, opacityPtr, sy, 0, 15, true, skyMap, blkMap, skyQ, ref skyTail, blkQ, ref blkTail, queueMask, ref anyChange);
            if (colPosX != null && MayReceiveFromNeighbor(col, colPosX, sy))
                SeedBorderStrip(col, colPosX, blockSlabs, opacityPtr, sy, 15, 0, true, skyMap, blkMap, skyQ, ref skyTail, blkQ, ref blkTail, queueMask, ref anyChange);
            if (colNegZ != null && MayReceiveFromNeighbor(col, colNegZ, sy))
                SeedBorderStrip(col, colNegZ, blockSlabs, opacityPtr, sy, 0, 15, false, skyMap, blkMap, skyQ, ref skyTail, blkQ, ref blkTail, queueMask, ref anyChange);
            if (colPosZ != null && MayReceiveFromNeighbor(col, colPosZ, sy))
                SeedBorderStrip(col, colPosZ, blockSlabs, opacityPtr, sy, 15, 0, false, skyMap, blkMap, skyQ, ref skyTail, blkQ, ref blkTail, queueMask, ref anyChange);
        }

        if (!anyChange) return false;

        if (skyTail != 0)
            ChunkLightJob.PropagateBfs(col->UniformBlock, blockSlabs, opacityPtr, skyMap, activeHeight, skyQ, ref skyHead, ref skyTail, queueMask);
        if (blkTail != 0)
            ChunkLightJob.PropagateBfs(col->UniformBlock, blockSlabs, opacityPtr, blkMap, activeHeight, blkQ, ref blkHead, ref blkTail, queueMask);

        byte changedSubMask = 0;
        ChunkLightJob.WritePackedLightSlabs(col, Slabs, skyMap, blkMap, topSy, hasBlk: true, &changedSubMask);
        if (changedSubMask != 0)
            col->DirtySubMask |= changedSubMask;
        return changedSubMask != 0;
    }

    private void SeedBorderStrip(
        VoxelColumnStorage* col,
        VoxelColumnStorage* neighbor,
        byte** blockSlabs,
        byte* opacityPtr,
        int sy,
        int localFixed, int neighborFixed,
        bool xAxis,
        byte* skyMap, byte* blkMap,
        ushort* skyQ, ref int skyTail,
        ushort* blkQ, ref int blkTail,
        int queueMask,
        ref bool anyChange)
    {
        int nLId = neighbor->LightSlabIds[sy];
        byte* nLSlab = nLId >= 0 ? WorldMap.GetLightSlabPtr(nLId) : null;
        byte nUniL = neighbor->UniformLight[sy];
        byte* bSlab = blockSlabs[sy];
        byte uniB = col->UniformBlock[sy];
        int yBase = sy << 4;

        for (int ly = 0; ly < 16; ly++)
        {
            int wy = yBase + ly;
            int yOff = ly << 8;
            int wyOff = wy << 8;
            for (int i = 0; i < 16; i++)
            {
                int localXz = xAxis ? ((i << 4) | localFixed) : ((localFixed << 4) | i);
                int neighXz = xAxis ? ((i << 4) | neighborFixed) : ((neighborFixed << 4) | i);

                byte nPacked = nLSlab != null ? nLSlab[yOff | neighXz] : nUniL;
                int nSky = nPacked >> 4;
                int nBlk = nPacked & 0x0F;
                if (nSky <= 1 && nBlk <= 1) continue;

                byte block = bSlab != null ? bSlab[yOff | localXz] : uniB;
                byte op = opacityPtr[block];
                if (op >= 15) continue;
                int atten = op > 0 ? op : 1;

                int cell = wyOff | localXz;
                int inSky = nSky - atten;
                int inBlk = nBlk - atten;

                if (inSky > skyMap[cell])
                {
                    skyMap[cell] = (byte)inSky;
                    int nt = (skyTail + 1) & queueMask;
                    if (nt != 0) { skyQ[skyTail] = (ushort)cell; skyTail = nt; }
                    anyChange = true;
                }
                if (inBlk > blkMap[cell])
                {
                    blkMap[cell] = (byte)inBlk;
                    int nt = (blkTail + 1) & queueMask;
                    if (nt != 0) { blkQ[blkTail] = (ushort)cell; blkTail = nt; }
                    anyChange = true;
                }
            }
        }
    }

    private void UnpackColumnLight(VoxelColumnStorage* col, byte* skyMap, byte* blkMap, int topSy)
    {
        Vector256<byte> maskLo = Vector256.Create((byte)0x0F);
        for (int sy = 0; sy <= topSy; sy++)
        {
            int offset = sy << 12;
            int lid = col->LightSlabIds[sy];
            if (lid < 0)
            {
                byte u = col->UniformLight[sy];
                Unsafe.InitBlock(skyMap + offset, (byte)(u >> 4), VoxelCoords.SubChunkVoxels);
                Unsafe.InitBlock(blkMap + offset, (byte)(u & 0x0F), VoxelCoords.SubChunkVoxels);
            }
            else
            {
                byte* src = Slabs.GetLightSlabPtr(lid);
                byte* dstSky = skyMap + offset;
                byte* dstBlk = blkMap + offset;
                if (Vector256.IsHardwareAccelerated)
                {
                    for (int i = 0; i < VoxelCoords.SubChunkVoxels; i += 32)
                    {
                        Vector256<byte> p = Vector256.Load(src + i);
                        Vector256<byte> s = Vector256.BitwiseAnd(Vector256.ShiftRightLogical(p.AsUInt16(), 4).AsByte(), maskLo);
                        Vector256<byte> b = Vector256.BitwiseAnd(p, maskLo);
                        Vector256.Store(s, dstSky + i);
                        Vector256.Store(b, dstBlk + i);
                    }
                }
                else
                {
                    for (int i = 0; i < VoxelCoords.SubChunkVoxels; i++)
                    {
                        byte p = src[i];
                        dstSky[i] = (byte)(p >> 4);
                        dstBlk[i] = (byte)(p & 0x0F);
                    }
                }
            }
        }
    }
}
