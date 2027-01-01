using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using XEngine.Jobs;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>One column meshing request executed in parallel by <see cref="GreedyMeshingJob"/>.</summary>
public unsafe struct ColumnMeshTask
{
    public VoxelColumnStorage* Column;
    public ColumnMeshBuffers* Output;
    public byte SubMask;   // Bitmask of dirty sub-chunks to rebuild (0..7)
    public byte LodLevel;  // 0 = 16x16x16 full detail, 1 = 2x2x2 downsampled far ring
}

/// <summary>
/// 100% unmanaged, zero-allocation <see cref="IJobParallelFor"/> MC-grade voxel mesher:
/// - Single 3x3 neighbor column lookup per column (0 hash lookups per voxel!)
/// - Instant uniform-opaque sub-chunk fast-skip + 27-slot pre-resolved slab border copy
/// - 16-voxel-per-instruction bitmask face culling (<c>opaqueRow</c>/<c>cubeRow</c> + <c>tzcnt</c> sparse iteration!)
/// - Zero-multiply stride-based 4-corner Smooth Vertex Lighting &amp; AO with open-sky fast path
/// - 6-axis greedy quad merging with 8-byte ulong keys + sparse row bitmasks
/// - Sloped flowing Water &amp; Waterfalls + Molten Lava liquid pass
/// - Procedural non-cube meshes: Torches, Lanterns, Campfires, Auto-Connecting Fences, Stairs, Slabs, X-Cross Flora
/// - Optional LOD1 (2x2x2 downsampled) far-ring meshing
/// </summary>
public unsafe struct GreedyMeshingJob : IJobParallelFor
{
    private const int Pad = 18;
    private const int PadArea = Pad * Pad;       // 324
    private const int PadVolume = Pad * Pad * Pad; // 5832

    public ColumnMeshTask* Tasks;
    public int Count;
    public VoxelWorldMapReader WorldMap;

    public void Execute(int index)
    {
        if ((uint)index >= (uint)Count) return;
        ref ColumnMeshTask task = ref Tasks[index];
        VoxelColumnStorage* col = task.Column;
        ColumnMeshBuffers* output = task.Output;
        if (col == null || output == null) return;

        byte mask = task.SubMask;
        byte lod = task.LodLevel;

        if (output->BuiltLodLevel != lod)
        {
            mask = 0xFF;
            output->BuiltLodLevel = lod;
        }

        // Pre-fetch 3x3 neighbor column pointers ONCE per column (8 lookups total vs 8,680 per column!)
        VoxelColumnStorage** n3x3 = stackalloc VoxelColumnStorage*[9];
        int cx = col->ChunkX;
        int cz = col->ChunkZ;
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int slotIdx = (dz + 1) * 3 + (dx + 1);
                if (dx == 0 && dz == 0)
                    n3x3[slotIdx] = col;
                else
                    n3x3[slotIdx] = WorldMap.TryGetColumnPtr(cx + dx, cz + dz, out VoxelColumnStorage* nb) ? nb : null;
            }
        }

        byte* flagsPtr = VoxelCatalog.FlagsPtr;

        for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
        {
            if ((mask & (1 << sy)) == 0)
                continue;

            SubChunkMeshBuffers* sub = output->GetSub(sy);
            sub->Clear();

            if (col->IsSubChunkEmptyAir(sy))
                continue;

            // Instant 5 ns skip for completely buried uniform-opaque sub-chunks (deep underground stone/deepslate!)
            bool uniformOpaque = col->BlockSlabIds[sy] < 0 && (flagsPtr[col->UniformBlock[sy]] & VoxelCatalog.FlagOpaque) != 0;
            if (uniformOpaque && AllSixNeighborsUniformOpaque(col, n3x3, sy, flagsPtr))
                continue;

            if (lod == 0)
                MeshSubChunkLod0(col, n3x3, sy, uniformOpaque, sub);
            else
                MeshSubChunkLod1(col, n3x3, sy, sub);
        }

        col->DirtySubMask = 0;
        col->State = ColumnGenState.Meshed;
        output->NeedsUpload = 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSubUniformOpaque(VoxelColumnStorage* c, int sy, byte* flagsPtr)
        => c != null && c->BlockSlabIds[sy] < 0 && (flagsPtr[c->UniformBlock[sy]] & VoxelCatalog.FlagOpaque) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AllSixNeighborsUniformOpaque(VoxelColumnStorage* col, VoxelColumnStorage** n3x3, int sy, byte* flagsPtr)
    {
        if (sy > 0 && !IsSubUniformOpaque(col, sy - 1, flagsPtr)) return false;
        if (sy < VoxelCoords.ColumnSubChunks - 1 && !IsSubUniformOpaque(col, sy + 1, flagsPtr)) return false;
        if (!IsSubUniformOpaque(n3x3[3], sy, flagsPtr)) return false; // -X
        if (!IsSubUniformOpaque(n3x3[5], sy, flagsPtr)) return false; // +X
        if (!IsSubUniformOpaque(n3x3[1], sy, flagsPtr)) return false; // -Z
        if (!IsSubUniformOpaque(n3x3[7], sy, flagsPtr)) return false; // +Z
        return true;
    }

    // =========================================================================
    // LOD0: Bitmask Face-Culled Greedy Meshing + Zero-Multiply Smooth Lighting + Liquids + Custom Meshes
    // =========================================================================

    private void MeshSubChunkLod0(VoxelColumnStorage* col, VoxelColumnStorage** n3x3, int sy, bool uniformOpaque, SubChunkMeshBuffers* sub)
    {
        byte* padBlocks = stackalloc byte[PadVolume];
        byte* padLights = stackalloc byte[PadVolume];
        uint* opaqueRow = stackalloc uint[PadArea]; // [py * 18 + pz], bit px (0..17) = IsOpaque
        uint* cubeRow = stackalloc uint[PadArea];   // [py * 18 + pz], bit px (1..16) = OpaqueCube or CutoutCube

        FillPaddedSnapshotAndBitmasks(col, n3x3, sy, padBlocks, padLights, opaqueRow, cubeRow, out bool hasSpecialBlocks);

        ulong* sliceMask = stackalloc ulong[256];
        ushort* rowBits = stackalloc ushort[16];
        ushort* xSliceBits = stackalloc ushort[256]; // [lx * 16 + ly] bit lz (for axis 0)

        byte* flagsPtr = VoxelCatalog.FlagsPtr;
        byte* shapePtr = VoxelCatalog.ShapePtr;
        byte* emitPtr = VoxelCatalog.EmissionPtr;
        byte* faceSlicePtr = VoxelCatalog.FaceSlicePtr;
        byte* biomeMap = col->BiomeMap;
        int yBase = sy << 4;

        // ---------------------------------------------------------------------
        // Axis 0 (+X face=0, -X face=1): 16 voxels/instruction bitmask culling!
        // ---------------------------------------------------------------------
        for (int face = 0; face < 2; face++)
        {
            bool positive = face == 0;
            int step = positive ? 1 : -1;
            uint dAllow = uniformOpaque ? (positive ? (1u << 15) : 1u) : 0xFFFFu;

            Unsafe.InitBlock(xSliceBits, 0, 256 * sizeof(ushort));
            uint activeD = 0;

            for (int ly = 0; ly < 16; ly++)
            {
                int rBase = (ly + 1) * Pad + 1;
                for (int lz = 0; lz < 16; lz++)
                {
                    int r = rBase + lz;
                    uint c = cubeRow[r];
                    if (c == 0) continue;
                    uint o = positive ? (opaqueRow[r] >> 1) : (opaqueRow[r] << 1);
                    uint e = ((c & ~o) >> 1) & dAllow;
                    if (e == 0) continue;

                    activeD |= e;
                    ushort zBit = (ushort)(1 << lz);
                    while (e != 0)
                    {
                        int lx = BitOperations.TrailingZeroCount(e);
                        e &= e - 1;
                        xSliceBits[(lx << 4) | ly] |= zBit;
                    }
                }
            }

            if (activeD == 0) continue;

            byte* faceLut = faceSlicePtr + (face << 8);
            while (activeD != 0)
            {
                int d = BitOperations.TrailingZeroCount(activeD);
                activeD &= activeD - 1;

                Unsafe.InitBlock(sliceMask, 0, 256 * sizeof(ulong));
                ushort nonZeroRows = 0;
                int xBase = d << 4;
                int px = d + 1;

                for (int v = 0; v < 16; v++) // v = ly
                {
                    uint uBits = xSliceBits[xBase | v];
                    if (uBits == 0) continue;

                    int pyOff = (v + 1) * PadArea;
                    int maskRow = v << 4;
                    ushort writtenCols = 0;

                    while (uBits != 0)
                    {
                        int u = BitOperations.TrailingZeroCount(uBits); // u = lz
                        uBits &= uBits - 1;

                        int pIdx = pyOff + (u + 1) * Pad + px;
                        byte block = padBlocks[pIdx];
                        int nIdx = pIdx + step;

                        byte sh = shapePtr[block];
                        if (sh == (byte)VoxelShape.CutoutCube && padBlocks[nIdx] == block)
                            continue;

                        byte emit = emitPtr[block];
                        ComputeFaceSmoothLightAndAO(
                            padBlocks, padLights, flagsPtr, nIdx, du: Pad, dv: PadArea, emit,
                            out int ao0, out int ao1, out int ao2, out int ao3,
                            out int sky0, out int sky1, out int sky2, out int sky3,
                            out int blk0, out int blk1, out int blk2, out int blk3);

                        byte texSlice = faceLut[block];
                        byte tintCode = (flagsPtr[block] & (VoxelCatalog.FlagBiomeTintAll | VoxelCatalog.FlagBiomeTintTop)) != 0
                            ? (byte)(biomeMap[(u << 4) | d] + 1)
                            : (byte)0;
                        byte emitFlag = emit >= 12 ? (byte)1 : (byte)0;
                        byte cutoutFlag = sh == (byte)VoxelShape.CutoutCube ? (byte)1 : (byte)0;

                        sliceMask[maskRow | u] = PackGreedyKey(
                            texSlice, ao0, ao1, ao2, ao3, sky0, sky1, sky2, sky3, blk0, blk1, blk2, blk3,
                            tintCode, emitFlag, cutoutFlag);
                        writtenCols |= (ushort)(1 << u);
                    }

                    if (writtenCols != 0)
                    {
                        rowBits[v] = writtenCols;
                        nonZeroRows |= (ushort)(1 << v);
                    }
                    else
                    {
                        rowBits[v] = 0;
                    }
                }

                if (nonZeroRows != 0)
                    EmitGreedySliceSparse(sliceMask, rowBits, nonZeroRows, 16, axis: 0, positive, d, yBase, scale: 1f, sub);
            }
        }

        // ---------------------------------------------------------------------
        // Axis 1 (+Y face=2, -Y face=3): zero-transpose 16-voxel bitmask culling!
        // ---------------------------------------------------------------------
        for (int face = 2; face < 4; face++)
        {
            bool positive = face == 2;
            int step = positive ? 1 : -1;
            int nStride = step * PadArea;
            int dStart = uniformOpaque ? (positive ? 15 : 0) : 0;
            int dEnd = uniformOpaque ? dStart : 15;
            byte* faceLut = faceSlicePtr + (face << 8);
            byte tintFlagMask = positive
                ? (byte)(VoxelCatalog.FlagBiomeTintAll | VoxelCatalog.FlagBiomeTintTop)
                : VoxelCatalog.FlagBiomeTintAll;

            for (int d = dStart; d <= dEnd; d++) // d = ly
            {
                int rBase = (d + 1) * Pad + 1;
                int nBase = (d + 1 + step) * Pad + 1;
                uint anyInSlice = 0;

                for (int v = 0; v < 16; v++) // v = lz
                {
                    uint e = (cubeRow[rBase + v] & ~opaqueRow[nBase + v]) >> 1;
                    rowBits[v] = (ushort)e;
                    anyInSlice |= e;
                }
                if (anyInSlice == 0) continue;

                Unsafe.InitBlock(sliceMask, 0, 256 * sizeof(ulong));
                ushort nonZeroRows = 0;
                int pyOff = (d + 1) * PadArea;

                for (int v = 0; v < 16; v++) // v = lz
                {
                    uint uBits = rowBits[v];
                    if (uBits == 0) continue;

                    int pzOff = pyOff + (v + 1) * Pad;
                    int maskRow = v << 4;
                    ushort writtenCols = 0;

                    while (uBits != 0)
                    {
                        int u = BitOperations.TrailingZeroCount(uBits); // u = lx
                        uBits &= uBits - 1;

                        int pIdx = pzOff + u + 1;
                        byte block = padBlocks[pIdx];
                        int nIdx = pIdx + nStride;

                        byte sh = shapePtr[block];
                        if (sh == (byte)VoxelShape.CutoutCube && padBlocks[nIdx] == block)
                            continue;

                        byte emit = emitPtr[block];
                        ComputeFaceSmoothLightAndAO(
                            padBlocks, padLights, flagsPtr, nIdx, du: 1, dv: Pad, emit,
                            out int ao0, out int ao1, out int ao2, out int ao3,
                            out int sky0, out int sky1, out int sky2, out int sky3,
                            out int blk0, out int blk1, out int blk2, out int blk3);

                        byte texSlice = faceLut[block];
                        byte tintCode = (flagsPtr[block] & tintFlagMask) != 0
                            ? (byte)(biomeMap[maskRow | u] + 1)
                            : (byte)0;
                        byte emitFlag = emit >= 12 ? (byte)1 : (byte)0;
                        byte cutoutFlag = sh == (byte)VoxelShape.CutoutCube ? (byte)1 : (byte)0;

                        sliceMask[maskRow | u] = PackGreedyKey(
                            texSlice, ao0, ao1, ao2, ao3, sky0, sky1, sky2, sky3, blk0, blk1, blk2, blk3,
                            tintCode, emitFlag, cutoutFlag);
                        writtenCols |= (ushort)(1 << u);
                    }

                    rowBits[v] = writtenCols;
                    if (writtenCols != 0) nonZeroRows |= (ushort)(1 << v);
                }

                if (nonZeroRows != 0)
                    EmitGreedySliceSparse(sliceMask, rowBits, nonZeroRows, 16, axis: 1, positive, d, yBase, scale: 1f, sub);
            }
        }

        // ---------------------------------------------------------------------
        // Axis 2 (+Z face=4, -Z face=5): zero-transpose 16-voxel bitmask culling!
        // ---------------------------------------------------------------------
        for (int face = 4; face < 6; face++)
        {
            bool positive = face == 4;
            int step = positive ? 1 : -1;
            int nStride = step * Pad;
            int dStart = uniformOpaque ? (positive ? 15 : 0) : 0;
            int dEnd = uniformOpaque ? dStart : 15;
            byte* faceLut = faceSlicePtr + (face << 8);

            for (int d = dStart; d <= dEnd; d++) // d = lz
            {
                int pz = d + 1;
                int npz = pz + step;
                uint anyInSlice = 0;

                for (int v = 0; v < 16; v++) // v = ly
                {
                    int yRow = (v + 1) * Pad;
                    uint e = (cubeRow[yRow + pz] & ~opaqueRow[yRow + npz]) >> 1;
                    rowBits[v] = (ushort)e;
                    anyInSlice |= e;
                }
                if (anyInSlice == 0) continue;

                Unsafe.InitBlock(sliceMask, 0, 256 * sizeof(ulong));
                ushort nonZeroRows = 0;
                int pzOff = pz * Pad;
                int biomeRow = d << 4;

                for (int v = 0; v < 16; v++) // v = ly
                {
                    uint uBits = rowBits[v];
                    if (uBits == 0) continue;

                    int pyzOff = (v + 1) * PadArea + pzOff;
                    int maskRow = v << 4;
                    ushort writtenCols = 0;

                    while (uBits != 0)
                    {
                        int u = BitOperations.TrailingZeroCount(uBits); // u = lx
                        uBits &= uBits - 1;

                        int pIdx = pyzOff + u + 1;
                        byte block = padBlocks[pIdx];
                        int nIdx = pIdx + nStride;

                        byte sh = shapePtr[block];
                        if (sh == (byte)VoxelShape.CutoutCube && padBlocks[nIdx] == block)
                            continue;

                        byte emit = emitPtr[block];
                        ComputeFaceSmoothLightAndAO(
                            padBlocks, padLights, flagsPtr, nIdx, du: 1, dv: PadArea, emit,
                            out int ao0, out int ao1, out int ao2, out int ao3,
                            out int sky0, out int sky1, out int sky2, out int sky3,
                            out int blk0, out int blk1, out int blk2, out int blk3);

                        byte texSlice = faceLut[block];
                        byte tintCode = (flagsPtr[block] & (VoxelCatalog.FlagBiomeTintAll | VoxelCatalog.FlagBiomeTintTop)) != 0
                            ? (byte)(biomeMap[biomeRow | u] + 1)
                            : (byte)0;
                        byte emitFlag = emit >= 12 ? (byte)1 : (byte)0;
                        byte cutoutFlag = sh == (byte)VoxelShape.CutoutCube ? (byte)1 : (byte)0;

                        sliceMask[maskRow | u] = PackGreedyKey(
                            texSlice, ao0, ao1, ao2, ao3, sky0, sky1, sky2, sky3, blk0, blk1, blk2, blk3,
                            tintCode, emitFlag, cutoutFlag);
                        writtenCols |= (ushort)(1 << u);
                    }

                    rowBits[v] = writtenCols;
                    if (writtenCols != 0) nonZeroRows |= (ushort)(1 << v);
                }

                if (nonZeroRows != 0)
                    EmitGreedySliceSparse(sliceMask, rowBits, nonZeroRows, 16, axis: 2, positive, d, yBase, scale: 1f, sub);
            }
        }

        // 2. Skip Pass 2 completely when sub-chunk contains zero liquids or non-cube shapes (~80% of sub-chunks!)
        if (!hasSpecialBlocks)
            return;

        for (int ly = 0; ly < 16; ly++)
        {
            int pyOff = (ly + 1) * PadArea;
            for (int lz = 0; lz < 16; lz++)
            {
                int pzOff = pyOff + (lz + 1) * Pad + 1;
                // Quick skip if row has zero non-cube blocks! (Skip all-zero rows via two ulong loads)
                ulong lo8 = *(ulong*)(padBlocks + pzOff);
                ulong hi8 = *(ulong*)(padBlocks + pzOff + 8);
                if ((lo8 | hi8) == 0) continue;

                for (int lx = 0; lx < 16; lx++)
                {
                    int pi = pzOff + lx;
                    byte block = padBlocks[pi];
                    if (block == (byte)VoxelId.Air) continue;

                    VoxelShape shape = (VoxelShape)shapePtr[block];
                    if (shape <= VoxelShape.CutoutCube)
                        continue;

                    if (shape == VoxelShape.Liquid)
                    {
                        byte biomeCode = (byte)(biomeMap[(lz << 4) | lx] + 1);
                        EmitLiquidCell(padBlocks, padLights, lx, ly, lz, yBase, block, biomeCode, sub);
                    }
                    else
                    {
                        byte packedLight = padLights[pi];
                        byte emit = emitPtr[block];
                        if (emit > (packedLight & 0x0F))
                            packedLight = (byte)((packedLight & 0xF0) | emit);
                        byte tintCode = (flagsPtr[block] & (VoxelCatalog.FlagBiomeTintAll | VoxelCatalog.FlagBiomeTintTop)) != 0
                            ? (byte)(biomeMap[(lz << 4) | lx] + 1)
                            : (byte)0;

                        EmitCustomBlockMesh(padBlocks, lx, ly, lz, yBase, block, shape, packedLight, tintCode, sub);
                    }
                }
            }
        }
    }

    // =========================================================================
    // Sloped Flowing Water, Waterfalls & Glowing Molten Lava
    // =========================================================================

    private static void EmitLiquidCell(
        byte* padBlocks, byte* padLights,
        int lx, int ly, int lz, int yBase, byte block, byte biomeCode,
        SubChunkMeshBuffers* sub)
    {
        bool isLava = VoxelCatalog.IsLava(block);
        int px = lx + 1, py = ly + 1, pz = lz + 1;
        byte above = padBlocks[PadIndex(px, py + 1, pz)];
        bool sameAbove = isLava ? VoxelCatalog.IsLava(above) : VoxelCatalog.IsWater(above);

        float h00, h10, h11, h01;
        if (sameAbove || block == (byte)VoxelId.WaterFalling)
        {
            h00 = h10 = h11 = h01 = 1.0f;
        }
        else
        {
            h00 = SampleLiquidCornerHeight(padBlocks, px, py, pz, -1, -1, isLava);
            h10 = SampleLiquidCornerHeight(padBlocks, px, py, pz, +1, -1, isLava);
            h11 = SampleLiquidCornerHeight(padBlocks, px, py, pz, +1, +1, isLava);
            h01 = SampleLiquidCornerHeight(padBlocks, px, py, pz, -1, +1, isLava);
        }

        // Measure water column depth (1..8 blocks) within padded sub-chunk for crystal-clear shallow aqua vs deep sapphire!
        int waterDepth = 1;
        if (!isLava)
        {
            for (int dy = 1; dy <= 7 && py - dy >= 0; dy++)
            {
                if (VoxelCatalog.IsWater(padBlocks[PadIndex(px, py - dy, pz)]))
                    waterDepth++;
                else
                    break;
            }
            // If bottom of sub-chunk is still water, treat as deep channel
            if (py - waterDepth < 0) waterDepth = Math.Max(waterDepth, 6);
        }
        byte depthByte = isLava ? (byte)255 : (byte)Math.Clamp(waterDepth * 34, 34, 255);

        byte packedL = padLights[PadIndex(px, py, pz)];
        byte skyB = (byte)(((packedL >> 4) & 0x0F) * 17);
        byte blkB = isLava ? (byte)255 : (byte)((packedL & 0x0F) * 17);
        var col32 = new Color32(depthByte, skyB, blkB, biomeCode);
        var uv2 = new Float2(isLava ? VoxelCatalog.SliceLava : VoxelCatalog.SliceWater, isLava ? 1f : 0f);
        float wy = yBase + ly;

        if (!sameAbove)
        {
            uint bv = (uint)sub->WaterVertices.Length;
            sub->WaterVertices.EnsureAdditional(4);
            sub->WaterIndices.EnsureAdditional(6);
            Float3 n = new(0f, 1f, 0f);
            sub->WaterVertices.Add(new VoxelVertex { Position = new Float3(lx, wy + h00, lz), Normal = n, UV = new Float2(0, 0), UV2 = uv2, Color = col32 });
            sub->WaterVertices.Add(new VoxelVertex { Position = new Float3(lx + 1, wy + h10, lz), Normal = n, UV = new Float2(1, 0), UV2 = uv2, Color = col32 });
            sub->WaterVertices.Add(new VoxelVertex { Position = new Float3(lx + 1, wy + h11, lz + 1), Normal = n, UV = new Float2(1, 1), UV2 = uv2, Color = col32 });
            sub->WaterVertices.Add(new VoxelVertex { Position = new Float3(lx, wy + h01, lz + 1), Normal = n, UV = new Float2(0, 1), UV2 = uv2, Color = col32 });
            sub->WaterIndices.Add(bv + 0); sub->WaterIndices.Add(bv + 2); sub->WaterIndices.Add(bv + 1);
            sub->WaterIndices.Add(bv + 0); sub->WaterIndices.Add(bv + 3); sub->WaterIndices.Add(bv + 2);
        }

        EmitLiquidSide(padBlocks, px + 1, py, pz, isLava, new Float3(1, 0, 0),
            new Float3(lx + 1, wy, lz), new Float3(lx + 1, wy, lz + 1),
            new Float3(lx + 1, wy + h11, lz + 1), new Float3(lx + 1, wy + h10, lz), uv2, col32, sub);
        EmitLiquidSide(padBlocks, px - 1, py, pz, isLava, new Float3(-1, 0, 0),
            new Float3(lx, wy, lz + 1), new Float3(lx, wy, lz),
            new Float3(lx, wy + h00, lz), new Float3(lx, wy + h01, lz + 1), uv2, col32, sub);
        EmitLiquidSide(padBlocks, px, py, pz + 1, isLava, new Float3(0, 0, 1),
            new Float3(lx + 1, wy, lz + 1), new Float3(lx, wy, lz + 1),
            new Float3(lx, wy + h01, lz + 1), new Float3(lx + 1, wy + h11, lz + 1), uv2, col32, sub);
        EmitLiquidSide(padBlocks, px, py, pz - 1, isLava, new Float3(0, 0, -1),
            new Float3(lx, wy, lz), new Float3(lx + 1, wy, lz),
            new Float3(lx + 1, wy + h10, lz), new Float3(lx, wy + h00, lz), uv2, col32, sub);
    }

    private static void EmitLiquidSide(
        byte* padBlocks, int nx, int ny, int nz, bool isLava, Float3 normal,
        Float3 b0, Float3 b1, Float3 t1, Float3 t0, Float2 uv2, Color32 col32, SubChunkMeshBuffers* sub)
    {
        byte nb = padBlocks[PadIndex(nx, ny, nz)];
        if (VoxelCatalog.IsOpaque(nb)) return;
        if (isLava ? VoxelCatalog.IsLava(nb) : VoxelCatalog.IsWater(nb)) return;

        uint bv = (uint)sub->WaterVertices.Length;
        sub->WaterVertices.EnsureAdditional(4);
        sub->WaterIndices.EnsureAdditional(6);
        sub->WaterVertices.Add(new VoxelVertex { Position = b0, Normal = normal, UV = new Float2(0, 0), UV2 = uv2, Color = col32 });
        sub->WaterVertices.Add(new VoxelVertex { Position = b1, Normal = normal, UV = new Float2(1, 0), UV2 = uv2, Color = col32 });
        sub->WaterVertices.Add(new VoxelVertex { Position = t1, Normal = normal, UV = new Float2(1, 1), UV2 = uv2, Color = col32 });
        sub->WaterVertices.Add(new VoxelVertex { Position = t0, Normal = normal, UV = new Float2(0, 1), UV2 = uv2, Color = col32 });
        sub->WaterIndices.Add(bv + 0); sub->WaterIndices.Add(bv + 1); sub->WaterIndices.Add(bv + 2);
        sub->WaterIndices.Add(bv + 0); sub->WaterIndices.Add(bv + 2); sub->WaterIndices.Add(bv + 3);
    }

    private static float SampleLiquidCornerHeight(byte* padBlocks, int px, int py, int pz, int dx, int dz, bool isLava)
    {
        float sum = 0f;
        int weight = 0;
        for (int oz = 0; oz <= 1; oz++)
        {
            for (int ox = 0; ox <= 1; ox++)
            {
                int sx = px + ox * dx;
                int sz = pz + oz * dz;
                byte above = padBlocks[PadIndex(sx, py + 1, sz)];
                if (isLava ? VoxelCatalog.IsLava(above) : VoxelCatalog.IsWater(above))
                    return 1.0f;
                byte cell = padBlocks[PadIndex(sx, py, sz)];
                if (isLava ? VoxelCatalog.IsLava(cell) : VoxelCatalog.IsWater(cell))
                {
                    float h = VoxelCatalog.GetLiquidHeight(cell);
                    int w = VoxelCatalog.GetLiquidLevel(cell) == 0 ? 4 : 1;
                    sum += h * w;
                    weight += w;
                }
                else if (!VoxelCatalog.IsSolid(cell))
                {
                    weight += 1;
                }
            }
        }
        return weight > 0 ? Math.Clamp(sum / weight, 0.14f, 0.94f) : 0.88f;
    }

    // =========================================================================
    // Procedural Non-Cube MC Block Meshes (Torch, Lantern, Campfire, Fence, Stairs, Slab, CrossFlora)
    // =========================================================================

    private static void EmitCustomBlockMesh(
        byte* padBlocks,
        int lx, int ly, int lz, int yBase,
        byte block, VoxelShape shape,
        byte packedLight, byte tintCode,
        SubChunkMeshBuffers* sub)
    {
        byte skyB = (byte)(((packedLight >> 4) & 0x0F) * 17);
        byte blkB = (byte)((packedLight & 0x0F) * 17);
        var col = new Color32(248, skyB, blkB, tintCode);
        float bx = lx, by = yBase + ly, bz = lz;

        switch (shape)
        {
            case VoxelShape.CrossFlora:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosY);
                var uv2 = new Float2(slice, 0f);
                const float inset = 0.14f;
                EmitDoubleSidedQuad(ref sub->CutoutVertices, ref sub->CutoutIndices,
                    new Float3(bx + inset, by, bz + inset),
                    new Float3(bx + 1f - inset, by, bz + 1f - inset),
                    new Float3(bx + 1f - inset, by + 0.94f, bz + 1f - inset),
                    new Float3(bx + inset, by + 0.94f, bz + inset),
                    new Float3(0f, 1f, 0f), uv2, col);
                EmitDoubleSidedQuad(ref sub->CutoutVertices, ref sub->CutoutIndices,
                    new Float3(bx + inset, by, bz + 1f - inset),
                    new Float3(bx + 1f - inset, by, bz + inset),
                    new Float3(bx + 1f - inset, by + 0.94f, bz + inset),
                    new Float3(bx + inset, by + 0.94f, bz + 1f - inset),
                    new Float3(0f, 1f, 0f), uv2, col);
                break;
            }

            case VoxelShape.TorchFloor:
            case VoxelShape.TorchWallPosX:
            case VoxelShape.TorchWallNegX:
            case VoxelShape.TorchWallPosZ:
            case VoxelShape.TorchWallNegZ:
            {
                float tiltX = shape == VoxelShape.TorchWallPosX ? 0.22f : (shape == VoxelShape.TorchWallNegX ? -0.22f : 0f);
                float tiltZ = shape == VoxelShape.TorchWallPosZ ? 0.22f : (shape == VoxelShape.TorchWallNegZ ? -0.22f : 0f);
                float offX = shape == VoxelShape.TorchWallPosX ? -0.34f : (shape == VoxelShape.TorchWallNegX ? 0.34f : 0f);
                float offZ = shape == VoxelShape.TorchWallPosZ ? -0.34f : (shape == VoxelShape.TorchWallNegZ ? 0.34f : 0f);
                float baseY = shape == VoxelShape.TorchFloor ? 0f : 0.22f;

                var stickCol = new Color32(255, skyB, 255, 0);
                EmitTiltedBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices,
                    bx + 0.5f + offX, by + baseY, bz + 0.5f + offZ,
                    0.068f, 0.48f, 0.068f, tiltX, tiltZ, VoxelCatalog.SliceOakLogSide, 0f, stickCol);
                EmitTiltedBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices,
                    bx + 0.5f + offX + tiltX * 0.80f, by + baseY + 0.48f, bz + 0.5f + offZ + tiltZ * 0.80f,
                    0.080f, 0.16f, 0.080f, tiltX * 0.25f, tiltZ * 0.25f, VoxelCatalog.SliceTorchEmber, 1.0f, stickCol);
                break;
            }

            case VoxelShape.Lantern:
            {
                var brightCol = new Color32(255, skyB, 255, 0);
                bool hungFromCeiling = VoxelCatalog.IsSolid(padBlocks[PadIndex(lx + 1, ly + 2, lz + 1)]);
                float yOff = hungFromCeiling ? 0.16f : 0f;
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices,
                    bx + 0.31f, by + yOff, bz + 0.31f, bx + 0.69f, by + yOff + 0.08f, bz + 0.69f,
                    VoxelCatalog.SliceDeepSlate, 0f, brightCol);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices,
                    bx + 0.34f, by + yOff + 0.50f, bz + 0.34f, bx + 0.66f, by + yOff + 0.58f, bz + 0.66f,
                    VoxelCatalog.SliceDeepSlate, 0f, brightCol);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices,
                    bx + 0.32f, by + yOff + 0.08f, bz + 0.32f, bx + 0.68f, by + yOff + 0.50f, bz + 0.68f,
                    VoxelCatalog.SliceLanternSide, 1.0f, brightCol);
                if (hungFromCeiling)
                {
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices,
                        bx + 0.45f, by + yOff + 0.58f, bz + 0.45f, bx + 0.55f, by + 1.0f, bz + 0.55f,
                        VoxelCatalog.SliceDeepSlate, 0f, brightCol);
                }
                break;
            }

            case VoxelShape.Campfire:
            {
                var brightCol = new Color32(255, skyB, 255, 0);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.06f, by, bz + 0.06f, bx + 0.94f, by + 0.24f, bz + 0.28f, VoxelCatalog.SliceOakLogSide, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.06f, by, bz + 0.72f, bx + 0.94f, by + 0.24f, bz + 0.94f, VoxelCatalog.SliceOakLogSide, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.06f, by + 0.14f, bz + 0.06f, bx + 0.28f, by + 0.38f, bz + 0.94f, VoxelCatalog.SliceOakLogSide, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.72f, by + 0.14f, bz + 0.06f, bx + 0.94f, by + 0.38f, bz + 0.94f, VoxelCatalog.SliceOakLogSide, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.24f, by + 0.02f, bz + 0.24f, bx + 0.76f, by + 0.26f, bz + 0.76f, VoxelCatalog.SliceCampfireEmber, 1.0f, brightCol);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.36f, by + 0.26f, bz + 0.36f, bx + 0.64f, by + 0.64f, bz + 0.64f, VoxelCatalog.SliceTorchEmber, 1.0f, brightCol);
                break;
            }

            case VoxelShape.Fence:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosX);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.375f, by, bz + 0.375f, bx + 0.625f, by + 1.0f, bz + 0.625f, slice, 0f, col);
                int px = lx + 1, py = ly + 1, pz = lz + 1;
                if (ConnectsFence(padBlocks[PadIndex(px + 1, py, pz)]))
                {
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.625f, by + 0.75f, bz + 0.44f, bx + 1.0f, by + 0.92f, bz + 0.56f, slice, 0f, col);
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.625f, by + 0.36f, bz + 0.44f, bx + 1.0f, by + 0.53f, bz + 0.56f, slice, 0f, col);
                }
                if (ConnectsFence(padBlocks[PadIndex(px - 1, py, pz)]))
                {
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by + 0.75f, bz + 0.44f, bx + 0.375f, by + 0.92f, bz + 0.56f, slice, 0f, col);
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by + 0.36f, bz + 0.44f, bx + 0.375f, by + 0.53f, bz + 0.56f, slice, 0f, col);
                }
                if (ConnectsFence(padBlocks[PadIndex(px, py, pz + 1)]))
                {
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.44f, by + 0.75f, bz + 0.625f, bx + 0.56f, by + 0.92f, bz + 1.0f, slice, 0f, col);
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.44f, by + 0.36f, bz + 0.625f, bx + 0.56f, by + 0.53f, bz + 1.0f, slice, 0f, col);
                }
                if (ConnectsFence(padBlocks[PadIndex(px, py, pz - 1)]))
                {
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.44f, by + 0.75f, bz, bx + 0.56f, by + 0.92f, bz + 0.375f, slice, 0f, col);
                    EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.44f, by + 0.36f, bz, bx + 0.56f, by + 0.53f, bz + 0.375f, slice, 0f, col);
                }
                break;
            }

            case VoxelShape.Stairs:
            case VoxelShape.StairsPosZ:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosX);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by, bz, bx + 1f, by + 0.5f, bz + 1f, slice, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by + 0.5f, bz + 0.5f, bx + 1f, by + 1.0f, bz + 1f, slice, 0f, col);
                break;
            }

            case VoxelShape.StairsNegZ:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosX);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by, bz, bx + 1f, by + 0.5f, bz + 1f, slice, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by + 0.5f, bz, bx + 1f, by + 1.0f, bz + 0.5f, slice, 0f, col);
                break;
            }

            case VoxelShape.StairsPosX:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosX);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by, bz, bx + 1f, by + 0.5f, bz + 1f, slice, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.5f, by + 0.5f, bz, bx + 1f, by + 1.0f, bz + 1f, slice, 0f, col);
                break;
            }

            case VoxelShape.StairsNegX:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosX);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by, bz, bx + 1f, by + 0.5f, bz + 1f, slice, 0f, col);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by + 0.5f, bz, bx + 0.5f, by + 1.0f, bz + 1f, slice, 0f, col);
                break;
            }

            case VoxelShape.DoorClosedNS:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosZ);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by, bz + 0.40f, bx + 1f, by + 1.0f, bz + 0.60f, slice, 0f, col);
                break;
            }

            case VoxelShape.DoorClosedEW:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosX);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.40f, by, bz, bx + 0.60f, by + 1.0f, bz + 1f, slice, 0f, col);
                break;
            }

            case VoxelShape.DoorOpenNS:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosX);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx + 0.02f, by, bz, bx + 0.22f, by + 1.0f, bz + 1f, slice, 0f, col);
                break;
            }

            case VoxelShape.DoorOpenEW:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosZ);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by, bz + 0.02f, bx + 1f, by + 1.0f, bz + 0.22f, slice, 0f, col);
                break;
            }

            case VoxelShape.SlabBottom:
            {
                byte slice = VoxelCatalog.GetFaceSlice(block, VoxelFace.PosY);
                EmitAxisBox(ref sub->OpaqueVertices, ref sub->OpaqueIndices, bx, by, bz, bx + 1f, by + 0.5f, bz + 1f, slice, 0f, col);
                break;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ConnectsFence(byte nb)
        => nb == (byte)VoxelId.OakFence || VoxelCatalog.IsOpaque(nb);

    private static void EmitDoubleSidedQuad(
        ref UnmanagedMeshList<VoxelVertex> verts, ref UnmanagedMeshList<uint> idxs,
        Float3 p0, Float3 p1, Float3 p2, Float3 p3, Float3 normal, Float2 uv2, Color32 col)
    {
        uint b = (uint)verts.Length;
        verts.EnsureAdditional(4);
        idxs.EnsureAdditional(6);
        verts.Add(new VoxelVertex { Position = p0, Normal = normal, UV = new Float2(0, 0), UV2 = uv2, Color = col });
        verts.Add(new VoxelVertex { Position = p1, Normal = normal, UV = new Float2(1, 0), UV2 = uv2, Color = col });
        verts.Add(new VoxelVertex { Position = p2, Normal = normal, UV = new Float2(1, 1), UV2 = uv2, Color = col });
        verts.Add(new VoxelVertex { Position = p3, Normal = normal, UV = new Float2(0, 1), UV2 = uv2, Color = col });
        idxs.Add(b + 0); idxs.Add(b + 1); idxs.Add(b + 2);
        idxs.Add(b + 0); idxs.Add(b + 2); idxs.Add(b + 3);
    }

    private static void EmitAxisBox(
        ref UnmanagedMeshList<VoxelVertex> verts, ref UnmanagedMeshList<uint> idxs,
        float x0, float y0, float z0, float x1, float y1, float z1,
        byte texSlice, float emissive, Color32 col)
    {
        var uv2 = new Float2(texSlice, emissive);
        float dx = x1 - x0, dy = y1 - y0, dz = z1 - z0;
        AddBoxFace(ref verts, ref idxs, new(x1, y0, z0), new(x1, y0, z1), new(x1, y1, z1), new(x1, y1, z0), new(1, 0, 0), dz, dy, uv2, col, reverse: true);
        AddBoxFace(ref verts, ref idxs, new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), new(-1, 0, 0), dz, dy, uv2, col, reverse: false);
        AddBoxFace(ref verts, ref idxs, new(x0, y1, z0), new(x1, y1, z0), new(x1, y1, z1), new(x0, y1, z1), new(0, 1, 0), dx, dz, uv2, col, reverse: true);
        AddBoxFace(ref verts, ref idxs, new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), new(0, -1, 0), dx, dz, uv2, col, reverse: false);
        AddBoxFace(ref verts, ref idxs, new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1), new(0, 0, 1), dx, dy, uv2, col, reverse: false);
        AddBoxFace(ref verts, ref idxs, new(x0, y0, z0), new(x1, y0, z0), new(x1, y1, z0), new(x0, y1, z0), new(0, 0, -1), dx, dy, uv2, col, reverse: true);
    }

    private static void EmitTiltedBox(
        ref UnmanagedMeshList<VoxelVertex> verts, ref UnmanagedMeshList<uint> idxs,
        float cx, float y0, float cz,
        float hx, float h, float hz,
        float tiltX, float tiltZ,
        byte texSlice, float emissive, Color32 col)
    {
        var uv2 = new Float2(texSlice, emissive);
        float tx = cx + tiltX, tz = cz + tiltZ, y1 = y0 + h;

        Float3 b00 = new(cx - hx, y0, cz - hz);
        Float3 b10 = new(cx + hx, y0, cz - hz);
        Float3 b11 = new(cx + hx, y0, cz + hz);
        Float3 b01 = new(cx - hx, y0, cz + hz);

        Float3 t00 = new(tx - hx, y1, tz - hz);
        Float3 t10 = new(tx + hx, y1, tz - hz);
        Float3 t11 = new(tx + hx, y1, tz + hz);
        Float3 t01 = new(tx - hx, y1, tz + hz);

        AddBoxFace(ref verts, ref idxs, b10, b11, t11, t10, new(1, 0, 0), 1f, 1f, uv2, col, reverse: true);
        AddBoxFace(ref verts, ref idxs, b00, b01, t01, t00, new(-1, 0, 0), 1f, 1f, uv2, col, reverse: false);
        AddBoxFace(ref verts, ref idxs, t00, t10, t11, t01, new(0, 1, 0), 1f, 1f, uv2, col, reverse: true);
        AddBoxFace(ref verts, ref idxs, b00, b10, b11, b01, new(0, -1, 0), 1f, 1f, uv2, col, reverse: false);
        AddBoxFace(ref verts, ref idxs, b01, b11, t11, t01, new(0, 0, 1), 1f, 1f, uv2, col, reverse: false);
        AddBoxFace(ref verts, ref idxs, b00, b10, t10, t00, new(0, 0, -1), 1f, 1f, uv2, col, reverse: true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddBoxFace(
        ref UnmanagedMeshList<VoxelVertex> verts, ref UnmanagedMeshList<uint> idxs,
        Float3 p0, Float3 p1, Float3 p2, Float3 p3, Float3 n, float uLen, float vLen, Float2 uv2, Color32 col, bool reverse)
    {
        uint b = (uint)verts.Length;
        verts.EnsureAdditional(4);
        idxs.EnsureAdditional(6);
        verts.Add(new VoxelVertex { Position = p0, Normal = n, UV = new Float2(0, 0), UV2 = uv2, Color = col });
        verts.Add(new VoxelVertex { Position = p1, Normal = n, UV = new Float2(uLen, 0), UV2 = uv2, Color = col });
        verts.Add(new VoxelVertex { Position = p2, Normal = n, UV = new Float2(uLen, vLen), UV2 = uv2, Color = col });
        verts.Add(new VoxelVertex { Position = p3, Normal = n, UV = new Float2(0, vLen), UV2 = uv2, Color = col });
        if (!reverse)
        {
            idxs.Add(b + 0); idxs.Add(b + 1); idxs.Add(b + 2);
            idxs.Add(b + 0); idxs.Add(b + 2); idxs.Add(b + 3);
        }
        else
        {
            idxs.Add(b + 0); idxs.Add(b + 2); idxs.Add(b + 1);
            idxs.Add(b + 0); idxs.Add(b + 3); idxs.Add(b + 2);
        }
    }

    // =========================================================================
    // LOD1: 8x8x8 Coarse Far-Ring Greedy Meshing (2x voxel stride, ~4-5x fewer tris)
    // =========================================================================

    private void MeshSubChunkLod1(VoxelColumnStorage* col, VoxelColumnStorage** n3x3, int sy, SubChunkMeshBuffers* sub)
    {
        byte* padBlocks = stackalloc byte[PadVolume];
        byte* padLights = stackalloc byte[PadVolume];
        uint* dummyO = stackalloc uint[PadArea];
        uint* dummyC = stackalloc uint[PadArea];
        FillPaddedSnapshotAndBitmasks(col, n3x3, sy, padBlocks, padLights, dummyO, dummyC, out _);

        const int cPad = 10;
        byte* cBlocks = stackalloc byte[cPad * cPad * cPad];
        byte* cLights = stackalloc byte[cPad * cPad * cPad];
        byte* flagsPtr = VoxelCatalog.FlagsPtr;

        for (int cy = 0; cy < cPad; cy++)
        {
            int sy0 = Math.Clamp(cy * 2 - 1, 0, Pad - 2);
            for (int cz = 0; cz < cPad; cz++)
            {
                int sz0 = Math.Clamp(cz * 2 - 1, 0, Pad - 2);
                for (int cx = 0; cx < cPad; cx++)
                {
                    int sx0 = Math.Clamp(cx * 2 - 1, 0, Pad - 2);
                    byte chosen = 0;
                    byte maxSky = 0, maxBlk = 0;
                    for (int dy = 1; dy >= 0; dy--)
                        for (int dz = 0; dz < 2; dz++)
                            for (int dx = 0; dx < 2; dx++)
                            {
                                int pi = PadIndex(sx0 + dx, sy0 + dy, sz0 + dz);
                                byte b = padBlocks[pi];
                                byte l = padLights[pi];
                                if ((byte)(l >> 4) > maxSky) maxSky = (byte)(l >> 4);
                                if ((byte)(l & 0x0F) > maxBlk) maxBlk = (byte)(l & 0x0F);
                                if (chosen == 0 || ((flagsPtr[chosen] & VoxelCatalog.FlagSolid) == 0 && (flagsPtr[b] & VoxelCatalog.FlagSolid) != 0))
                                    chosen = b;
                            }
                    int ci = (cy * cPad + cz) * cPad + cx;
                    cBlocks[ci] = chosen;
                    cLights[ci] = (byte)((maxSky << 4) | maxBlk);
                }
            }
        }

        ulong* sliceMask = stackalloc ulong[64];
        int yBase = sy << 4;

        for (int face = 0; face < 6; face++)
        {
            int axis = face >> 1;
            bool positive = (face & 1) == 0;
            int step = positive ? 1 : -1;

            for (int d = 0; d < 8; d++)
            {
                Unsafe.InitBlock(sliceMask, 0, 64 * sizeof(ulong));
                bool anyFace = false;

                for (int v = 0; v < 8; v++)
                {
                    for (int u = 0; u < 8; u++)
                    {
                        DecodeFaceCoords(axis, d, u, v, out int lx, out int ly, out int lz);
                        int ci = ((ly + 1) * cPad + (lz + 1)) * cPad + (lx + 1);
                        byte block = cBlocks[ci];
                        if (block == (byte)VoxelId.Air) continue;
                        byte bf = flagsPtr[block];
                        if ((bf & VoxelCatalog.FlagLiquid) != 0 || (bf & VoxelCatalog.FlagSolid) == 0) continue;

                        int nx = lx + (axis == 0 ? step : 0);
                        int ny = ly + (axis == 1 ? step : 0);
                        int nz = lz + (axis == 2 ? step : 0);
                        int ni = ((ny + 1) * cPad + (nz + 1)) * cPad + (nx + 1);
                        if ((flagsPtr[cBlocks[ni]] & VoxelCatalog.FlagOpaque) != 0) continue;

                        byte nl = cLights[ni];
                        int sky = (nl >> 4) & 0x0F;
                        int blk = nl & 0x0F;
                        byte texSlice = VoxelCatalog.GetFaceSlice(block, face);
                        byte tintCode = VoxelCatalog.IsBiomeTinted(block, face) ? (byte)(col->PrimaryBiome + 1) : (byte)0;
                        byte emit = VoxelCatalog.GetLightEmission(block) >= 12 ? (byte)1 : (byte)0;

                        sliceMask[(v << 3) | u] = PackGreedyKey(
                            texSlice, 3, 3, 3, 3, sky, sky, sky, sky, blk, blk, blk, blk, tintCode, emit, cutout: 0);
                        anyFace = true;
                    }
                }

                if (!anyFace) continue;
                EmitGreedySlice(sliceMask, 8, axis, positive, d, yBase, scale: 2f, sub);
            }
        }
    }

    // =========================================================================
    // Zero-Multiply Stride-Based 4-Corner Smooth Vertex Lighting & AO
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeFaceSmoothLightAndAO(
        byte* padBlocks,
        byte* padLights,
        byte* flagsPtr,
        int nIdx,
        int du,
        int dv,
        byte selfEmit,
        out int ao0, out int ao1, out int ao2, out int ao3,
        out int sky0, out int sky1, out int sky2, out int sky3,
        out int blk0, out int blk1, out int blk2, out int blk3)
    {
        int iU0 = nIdx - du;
        int iU1 = nIdx + du;
        int iV0 = nIdx - dv;
        int iV1 = nIdx + dv;
        int iC0 = iU0 - dv;
        int iC1 = iU1 - dv;
        int iC2 = iU1 + dv;
        int iC3 = iU0 + dv;

        int oU0 = (flagsPtr[padBlocks[iU0]] >> 1) & 1; // FlagOpaque == 1 << 1
        int oU1 = (flagsPtr[padBlocks[iU1]] >> 1) & 1;
        int oV0 = (flagsPtr[padBlocks[iV0]] >> 1) & 1;
        int oV1 = (flagsPtr[padBlocks[iV1]] >> 1) & 1;
        int oC0 = (flagsPtr[padBlocks[iC0]] >> 1) & 1;
        int oC1 = (flagsPtr[padBlocks[iC1]] >> 1) & 1;
        int oC2 = (flagsPtr[padBlocks[iC2]] >> 1) & 1;
        int oC3 = (flagsPtr[padBlocks[iC3]] >> 1) & 1;

        byte lA = padLights[nIdx];

        // Fast path (~65%+ of all exposed surface faces!): ZERO occlusion around face!
        if ((oU0 | oU1 | oV0 | oV1 | oC0 | oC1 | oC2 | oC3) == 0)
        {
            byte lU0 = padLights[iU0], lU1 = padLights[iU1], lV0 = padLights[iV0], lV1 = padLights[iV1];
            byte lC0 = padLights[iC0], lC1 = padLights[iC1], lC2 = padLights[iC2], lC3 = padLights[iC3];
            ao0 = ao1 = ao2 = ao3 = 3;

            if (((lU0 ^ lA) | (lU1 ^ lA) | (lV0 ^ lA) | (lV1 ^ lA) | (lC0 ^ lA) | (lC1 ^ lA) | (lC2 ^ lA) | (lC3 ^ lA)) == 0)
            {
                sky0 = sky1 = sky2 = sky3 = lA >> 4;
                int b = lA & 0x0F;
                if (selfEmit > b) b = selfEmit;
                blk0 = blk1 = blk2 = blk3 = b;
                return;
            }

            int sA = lA >> 4, bA = lA & 0x0F;
            int sU0 = lU0 >> 4, bU0 = lU0 & 0x0F;
            int sU1 = lU1 >> 4, bU1 = lU1 & 0x0F;
            int sV0 = lV0 >> 4, bV0 = lV0 & 0x0F;
            int sV1 = lV1 >> 4, bV1 = lV1 & 0x0F;

            sky0 = (sA + sU0 + sV0 + (lC0 >> 4) + 2) >> 2;
            sky1 = (sA + sU1 + sV0 + (lC1 >> 4) + 2) >> 2;
            sky2 = (sA + sU1 + sV1 + (lC2 >> 4) + 2) >> 2;
            sky3 = (sA + sU0 + sV1 + (lC3 >> 4) + 2) >> 2;

            int bk0 = (bA + bU0 + bV0 + (lC0 & 0x0F) + 2) >> 2;
            int bk1 = (bA + bU1 + bV0 + (lC1 & 0x0F) + 2) >> 2;
            int bk2 = (bA + bU1 + bV1 + (lC2 & 0x0F) + 2) >> 2;
            int bk3 = (bA + bU0 + bV1 + (lC3 & 0x0F) + 2) >> 2;
            blk0 = selfEmit > bk0 ? selfEmit : bk0;
            blk1 = selfEmit > bk1 ? selfEmit : bk1;
            blk2 = selfEmit > bk2 ? selfEmit : bk2;
            blk3 = selfEmit > bk3 ? selfEmit : bk3;
            return;
        }

        int sBase = lA >> 4;
        int bBase = lA & 0x0F;
        byte lU0g = padLights[iU0], lU1g = padLights[iU1], lV0g = padLights[iV0], lV1g = padLights[iV1];

        ResolveOccludedCorner(sBase, bBase, oU0, oV0, oC0, lU0g, lV0g, padLights[iC0], selfEmit, out ao0, out sky0, out blk0);
        ResolveOccludedCorner(sBase, bBase, oU1, oV0, oC1, lU1g, lV0g, padLights[iC1], selfEmit, out ao1, out sky1, out blk1);
        ResolveOccludedCorner(sBase, bBase, oU1, oV1, oC2, lU1g, lV1g, padLights[iC2], selfEmit, out ao2, out sky2, out blk2);
        ResolveOccludedCorner(sBase, bBase, oU0, oV1, oC3, lU0g, lV1g, padLights[iC3], selfEmit, out ao3, out sky3, out blk3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ResolveOccludedCorner(
        int skySum, int blkSum,
        int oS1, int oS2, int oC,
        byte l1, byte l2, byte lc,
        byte selfEmit,
        out int ao, out int smoothSky, out int smoothBlk)
    {
        bool bothSides = (oS1 & oS2) != 0;
        ao = bothSides ? 0 : (3 - (oS1 + oS2 + oC));

        int count = 1;
        if (oS1 == 0) { skySum += l1 >> 4; blkSum += l1 & 0x0F; count++; }
        if (oS2 == 0) { skySum += l2 >> 4; blkSum += l2 & 0x0F; count++; }
        if (!bothSides && oC == 0) { skySum += lc >> 4; blkSum += lc & 0x0F; count++; }

        if (count == 4)
        {
            smoothSky = (skySum + 2) >> 2;
            smoothBlk = (blkSum + 2) >> 2;
        }
        else if (count == 3)
        {
            smoothSky = (skySum * 342 + 512) >> 10;
            smoothBlk = (blkSum * 342 + 512) >> 10;
        }
        else if (count == 2)
        {
            smoothSky = (skySum + 1) >> 1;
            smoothBlk = (blkSum + 1) >> 1;
        }
        else
        {
            smoothSky = skySum;
            smoothBlk = blkSum;
        }
        if (selfEmit > smoothBlk) smoothBlk = selfEmit;
    }

    // =========================================================================
    // Sparse & Dense Greedy Slice Merging & Quad Emission (8-byte ulong keys)
    // =========================================================================

    private static void EmitGreedySliceSparse(
        ulong* mask, ushort* rowBits, ushort nonZeroRows, int grid,
        int axis, bool positive, int d, int yBase, float scale, SubChunkMeshBuffers* sub)
    {
        uint rows = nonZeroRows;
        while (rows != 0)
        {
            int v = BitOperations.TrailingZeroCount(rows);
            rows &= rows - 1;

            int rowOff = v * grid;
            uint cols = rowBits[v];
            while (cols != 0)
            {
                int u = BitOperations.TrailingZeroCount(cols);
                ulong key = mask[rowOff + u];
                if (key == 0)
                {
                    cols &= cols - 1;
                    continue;
                }

                int width = 1;
                while (u + width < grid && mask[rowOff + u + width] == key)
                    width++;

                int height = 1;
                bool canGrow = true;
                while (v + height < grid && canGrow)
                {
                    int nextRow = (v + height) * grid + u;
                    for (int k = 0; k < width; k++)
                    {
                        if (mask[nextRow + k] != key)
                        {
                            canGrow = false;
                            break;
                        }
                    }
                    if (canGrow) height++;
                }

                uint clearBits = ((1u << width) - 1u) << u;
                for (int dv = 0; dv < height; dv++)
                {
                    int r = (v + dv) * grid + u;
                    for (int du = 0; du < width; du++)
                        mask[r + du] = 0;
                    rowBits[v + dv] = (ushort)(rowBits[v + dv] & ~clearBits);
                }
                cols &= ~clearBits;

                EmitGreedyQuad(key, axis, positive, d, u, v, width, height, yBase, scale, sub);
            }
        }
    }

    private static void EmitGreedySlice(ulong* mask, int grid, int axis, bool positive, int d, int yBase, float scale, SubChunkMeshBuffers* sub)
    {
        for (int v = 0; v < grid; v++)
        {
            int rowOff = v * grid;
            for (int u = 0; u < grid; u++)
            {
                ulong key = mask[rowOff + u];
                if (key == 0) continue;

                int width = 1;
                while (u + width < grid && mask[rowOff + u + width] == key)
                    width++;

                int height = 1;
                bool canGrow = true;
                while (v + height < grid && canGrow)
                {
                    int row = (v + height) * grid + u;
                    for (int k = 0; k < width; k++)
                    {
                        if (mask[row + k] != key)
                        {
                            canGrow = false;
                            break;
                        }
                    }
                    if (canGrow) height++;
                }

                for (int dv = 0; dv < height; dv++)
                {
                    int row = (v + dv) * grid + u;
                    for (int du = 0; du < width; du++)
                        mask[row + du] = 0;
                }

                EmitGreedyQuad(key, axis, positive, d, u, v, width, height, yBase, scale, sub);
            }
        }
    }

    private static void EmitGreedyQuad(
        ulong lo,
        int axis, bool positive, int d,
        int u, int v, int width, int height,
        int yBase, float scale, SubChunkMeshBuffers* sub)
    {
        byte texSlice = (byte)(lo & 0xFF);
        int ao0 = (int)((lo >> 8) & 3);
        int ao1 = (int)((lo >> 10) & 3);
        int ao2 = (int)((lo >> 12) & 3);
        int ao3 = (int)((lo >> 14) & 3);
        int sky0 = (int)((lo >> 16) & 15);
        int sky1 = (int)((lo >> 20) & 15);
        int sky2 = (int)((lo >> 24) & 15);
        int sky3 = (int)((lo >> 28) & 15);
        int blk0 = (int)((lo >> 32) & 15);
        int blk1 = (int)((lo >> 36) & 15);
        int blk2 = (int)((lo >> 40) & 15);
        int blk3 = (int)((lo >> 44) & 15);
        byte tintCode = (byte)((lo >> 48) & 0xFF);
        float emissive = ((lo >> 56) & 1) != 0 ? 1f : 0f;
        bool isCutout = ((lo >> 57) & 1) != 0;

        float plane = (positive ? d + 1 : d) * scale;
        float u0 = u * scale, u1 = (u + width) * scale;
        float v0 = v * scale, v1 = (v + height) * scale;

        Float3 normal = axis switch
        {
            0 => positive ? new Float3(1f, 0f, 0f) : new Float3(-1f, 0f, 0f),
            1 => positive ? new Float3(0f, 1f, 0f) : new Float3(0f, -1f, 0f),
            _ => positive ? new Float3(0f, 0f, 1f) : new Float3(0f, 0f, -1f),
        };

        Float3 p0, p1, p2, p3;
        if (axis == 0)
        {
            p0 = new Float3(plane, yBase + v0, u0);
            p1 = new Float3(plane, yBase + v0, u1);
            p2 = new Float3(plane, yBase + v1, u1);
            p3 = new Float3(plane, yBase + v1, u0);
        }
        else if (axis == 1)
        {
            float y = yBase + plane;
            p0 = new Float3(u0, y, v0);
            p1 = new Float3(u1, y, v0);
            p2 = new Float3(u1, y, v1);
            p3 = new Float3(u0, y, v1);
        }
        else
        {
            p0 = new Float3(u0, yBase + v0, plane);
            p1 = new Float3(u1, yBase + v0, plane);
            p2 = new Float3(u1, yBase + v1, plane);
            p3 = new Float3(u0, yBase + v1, plane);
        }

        Float2 uv0 = new(0f, 0f);
        Float2 uv1 = new(width * scale, 0f);
        Float2 uv2 = new(width * scale, height * scale);
        Float2 uv3 = new(0f, height * scale);
        var uv2Val = new Float2(texSlice, emissive);

        var c0 = new Color32(AoToByte(ao0), (byte)(sky0 * 17), (byte)(blk0 * 17), tintCode);
        var c1 = new Color32(AoToByte(ao1), (byte)(sky1 * 17), (byte)(blk1 * 17), tintCode);
        var c2 = new Color32(AoToByte(ao2), (byte)(sky2 * 17), (byte)(blk2 * 17), tintCode);
        var c3 = new Color32(AoToByte(ao3), (byte)(sky3 * 17), (byte)(blk3 * 17), tintCode);

        ref UnmanagedMeshList<VoxelVertex> dstV = ref (isCutout ? ref sub->CutoutVertices : ref sub->OpaqueVertices);
        ref UnmanagedMeshList<uint> dstI = ref (isCutout ? ref sub->CutoutIndices : ref sub->OpaqueIndices);

        uint baseVert = (uint)dstV.Length;
        dstV.EnsureAdditional(4);
        dstI.EnsureAdditional(6);
        dstV.Add(new VoxelVertex { Position = p0, Normal = normal, UV = uv0, UV2 = uv2Val, Color = c0 });
        dstV.Add(new VoxelVertex { Position = p1, Normal = normal, UV = uv1, UV2 = uv2Val, Color = c1 });
        dstV.Add(new VoxelVertex { Position = p2, Normal = normal, UV = uv2, UV2 = uv2Val, Color = c2 });
        dstV.Add(new VoxelVertex { Position = p3, Normal = normal, UV = uv3, UV2 = uv2Val, Color = c3 });

        bool flipDiag = (ao0 + ao2 + blk0 + blk2) < (ao1 + ao3 + blk1 + blk3);
        AddQuadIndices(ref dstI, baseVert, axis, positive, flipDiag);
    }

    // =========================================================================
    // Zero-Hash-Lookup 18x18x18 Snapshot + Row Bitmask Construction + 27-Slot Border Copy
    // =========================================================================

    private void FillPaddedSnapshotAndBitmasks(
        VoxelColumnStorage* col,
        VoxelColumnStorage** n3x3,
        int sy,
        byte* padBlocks,
        byte* padLights,
        uint* opaqueRow,
        uint* cubeRow,
        out bool hasSpecialBlocks)
    {
        Unsafe.InitBlock(opaqueRow, 0, PadArea * sizeof(uint));
        Unsafe.InitBlock(cubeRow, 0, PadArea * sizeof(uint));

        byte* flagsPtr = VoxelCatalog.FlagsPtr;
        byte* shapePtr = VoxelCatalog.ShapePtr;
        int baseWy = sy << 4;

        int bSlabId = col->BlockSlabIds[sy];
        int lSlabId = col->LightSlabIds[sy];
        byte* bSlab = bSlabId >= 0 ? WorldMap.GetBlockSlabPtr(bSlabId) : null;
        byte* lSlab = lSlabId >= 0 ? WorldMap.GetLightSlabPtr(lSlabId) : null;
        byte uniB = col->UniformBlock[sy];
        byte uniL = col->UniformLight[sy];

        hasSpecialBlocks = false;

        // 1. Copy interior 16x16x16 & populate interior bits (1..16) of opaqueRow & cubeRow!
        if (bSlab == null)
        {
            byte uniShape = shapePtr[uniB];
            uint oBits = (flagsPtr[uniB] & VoxelCatalog.FlagOpaque) != 0 ? 0x1FFFEu : 0u;
            uint cBits = (uint)(uniShape - 1) <= 1u ? 0x1FFFEu : 0u;
            hasSpecialBlocks = uniShape > (byte)VoxelShape.CutoutCube;

            for (int ly = 0; ly < 16; ly++)
            {
                int dstY = (ly + 1) * PadArea;
                int rowY = (ly + 1) * Pad + 1;
                int srcY = ly << 8;
                for (int lz = 0; lz < 16; lz++)
                {
                    int dstOff = dstY + (lz + 1) * Pad + 1;
                    Unsafe.InitBlock(padBlocks + dstOff, uniB, 16);
                    if (lSlab != null) Buffer.MemoryCopy(lSlab + (srcY | (lz << 4)), padLights + dstOff, 16, 16);
                    else Unsafe.InitBlock(padLights + dstOff, uniL, 16);
                    opaqueRow[rowY + lz] = oBits;
                    cubeRow[rowY + lz] = cBits;
                }
            }
        }
        else
        {
            for (int ly = 0; ly < 16; ly++)
            {
                int dstY = (ly + 1) * PadArea;
                int rowY = (ly + 1) * Pad + 1;
                int srcY = ly << 8;

                for (int lz = 0; lz < 16; lz++)
                {
                    int srcOff = srcY | (lz << 4);
                    int dstOff = dstY + (lz + 1) * Pad + 1;
                    byte* rowSrc = bSlab + srcOff;

                    // 16-byte copy via two unaligned 64-bit stores (zero P/Invoke/memmove call overhead!)
                    ulong bLo = *(ulong*)rowSrc;
                    ulong bHi = *(ulong*)(rowSrc + 8);
                    *(ulong*)(padBlocks + dstOff) = bLo;
                    *(ulong*)(padBlocks + dstOff + 8) = bHi;

                    if (lSlab != null)
                    {
                        byte* lSrc = lSlab + srcOff;
                        *(ulong*)(padLights + dstOff) = *(ulong*)lSrc;
                        *(ulong*)(padLights + dstOff + 8) = *(ulong*)(lSrc + 8);
                    }
                    else
                    {
                        Unsafe.InitBlock(padLights + dstOff, uniL, 16);
                    }

                    if ((bLo | bHi) == 0) continue;

                    uint oBits = 0;
                    uint cBits = 0;
                    for (int lx = 0; lx < 16; lx++)
                    {
                        byte b = rowSrc[lx];
                        if (b == 0) continue;
                        uint bit = 1u << (lx + 1);
                        if ((flagsPtr[b] & VoxelCatalog.FlagOpaque) != 0) oBits |= bit;
                        byte sh = shapePtr[b];
                        if ((uint)(sh - 1) <= 1u) cBits |= bit;
                        else if (sh > 2) hasSpecialBlocks = true;
                    }
                    opaqueRow[rowY + lz] = oBits;
                    cubeRow[rowY + lz] = cBits;
                }
            }
        }

        // 2. Pre-resolve the 27 neighbor (dy in {-1,0,+1} x 3x3 columns) slab pointers ONCE per sub-chunk!
        byte** nbBlockSlabs = stackalloc byte*[27];
        byte** nbLightSlabs = stackalloc byte*[27];
        byte* nbUniBlock = stackalloc byte[27];
        byte* nbUniLight = stackalloc byte[27];

        for (int dyOff = 0; dyOff < 3; dyOff++)
        {
            int nsy = sy + dyOff - 1;
            bool yOob = (uint)nsy >= VoxelCoords.ColumnSubChunks;
            byte oobB = nsy < 0 ? (byte)VoxelId.Bedrock : (byte)VoxelId.Air;
            byte oobL = nsy < 0 ? (byte)0x00 : (byte)0xF0;

            for (int cIdx = 0; cIdx < 9; cIdx++)
            {
                int slot = dyOff * 9 + cIdx;
                if (yOob)
                {
                    nbBlockSlabs[slot] = null;
                    nbLightSlabs[slot] = null;
                    nbUniBlock[slot] = oobB;
                    nbUniLight[slot] = oobL;
                }
                else
                {
                    VoxelColumnStorage* nCol = n3x3[cIdx];
                    if (nCol != null)
                    {
                        int nbId = nCol->BlockSlabIds[nsy];
                        int nlId = nCol->LightSlabIds[nsy];
                        nbBlockSlabs[slot] = nbId >= 0 ? WorldMap.GetBlockSlabPtr(nbId) : null;
                        nbLightSlabs[slot] = nlId >= 0 ? WorldMap.GetLightSlabPtr(nlId) : null;
                        nbUniBlock[slot] = nCol->UniformBlock[nsy];
                        nbUniLight[slot] = nCol->UniformLight[nsy];
                    }
                    else
                    {
                        nbBlockSlabs[slot] = null;
                        nbLightSlabs[slot] = null;
                        // Encode null-neighbor fallback sentinel (255 -> per-wy sea fallback)
                        nbUniBlock[slot] = 255;
                        nbUniLight[slot] = 0xF0;
                    }
                }
            }
        }

        // 3. Fill 1-voxel outer border shell using pre-resolved 27-slot pointers & update opaqueRow bits!
        for (int py = 0; py < Pad; py++)
        {
            int dyOff = py == 0 ? 0 : (py == 17 ? 2 : 1);
            int nly = (py - 1) & 15;
            int wy = baseWy + py - 1;
            byte missingBlock = wy < VoxelCoords.SeaLevel - 8 ? (byte)VoxelId.Stone : (byte)VoxelId.Air;

            int yOffPad = py * PadArea;
            int yOffRow = py * Pad;
            int yOffSrc = nly << 8;
            int dySlotBase = dyOff * 9;
            bool borderY = py == 0 || py == 17;

            for (int pz = 0; pz < Pad; pz++)
            {
                bool borderYZ = borderY || pz == 0 || pz == 17;
                int czOff = pz == 0 ? 0 : (pz == 17 ? 2 : 1);
                int nlz = (pz - 1) & 15;
                int zOffPad = yOffPad + pz * Pad;
                int zOffSrc = yOffSrc | (nlz << 4);
                int rowIdx = yOffRow + pz;
                int czSlotBase = dySlotBase + czOff * 3;

                if (borderYZ)
                {
                    // Full 18-voxel border row (px = 0, px = 1..16 contiguous slice, px = 17)
                    uint oBits = opaqueRow[rowIdx];

                    // px = 0 (cxOff = 0, nlx = 15)
                    {
                        int s0 = czSlotBase;
                        byte* bs = nbBlockSlabs[s0];
                        byte* ls = nbLightSlabs[s0];
                        int idx = zOffSrc | 15;
                        byte b = bs != null ? bs[idx] : (nbUniBlock[s0] == 255 ? missingBlock : nbUniBlock[s0]);
                        padBlocks[zOffPad] = b;
                        padLights[zOffPad] = ls != null ? ls[idx] : nbUniLight[s0];
                        if ((flagsPtr[b] & VoxelCatalog.FlagOpaque) != 0) oBits |= 1u;
                    }

                    // px = 1..16 (cxOff = 1, nlx = 0..15) — contiguous 16-byte row copy!
                    {
                        int s1 = czSlotBase + 1;
                        byte* bs = nbBlockSlabs[s1];
                        byte* ls = nbLightSlabs[s1];
                        if (bs != null)
                        {
                            byte* src = bs + zOffSrc;
                            ulong lo = *(ulong*)src;
                            ulong hi = *(ulong*)(src + 8);
                            *(ulong*)(padBlocks + zOffPad + 1) = lo;
                            *(ulong*)(padBlocks + zOffPad + 9) = hi;
                            if ((lo | hi) != 0)
                            {
                                for (int lx = 0; lx < 16; lx++)
                                {
                                    if ((flagsPtr[src[lx]] & VoxelCatalog.FlagOpaque) != 0)
                                        oBits |= 1u << (lx + 1);
                                }
                            }
                        }
                        else
                        {
                            byte b = nbUniBlock[s1] == 255 ? missingBlock : nbUniBlock[s1];
                            Unsafe.InitBlock(padBlocks + zOffPad + 1, b, 16);
                            if ((flagsPtr[b] & VoxelCatalog.FlagOpaque) != 0) oBits |= 0x1FFFEu;
                        }

                        if (ls != null)
                        {
                            byte* lSrc = ls + zOffSrc;
                            *(ulong*)(padLights + zOffPad + 1) = *(ulong*)lSrc;
                            *(ulong*)(padLights + zOffPad + 9) = *(ulong*)(lSrc + 8);
                        }
                        else
                        {
                            Unsafe.InitBlock(padLights + zOffPad + 1, nbUniLight[s1], 16);
                        }
                    }

                    // px = 17 (cxOff = 2, nlx = 0)
                    {
                        int s2 = czSlotBase + 2;
                        byte* bs = nbBlockSlabs[s2];
                        byte* ls = nbLightSlabs[s2];
                        byte b = bs != null ? bs[zOffSrc] : (nbUniBlock[s2] == 255 ? missingBlock : nbUniBlock[s2]);
                        padBlocks[zOffPad + 17] = b;
                        padLights[zOffPad + 17] = ls != null ? ls[zOffSrc] : nbUniLight[s2];
                        if ((flagsPtr[b] & VoxelCatalog.FlagOpaque) != 0) oBits |= 1u << 17;
                    }

                    opaqueRow[rowIdx] = oBits;
                }
                else
                {
                    // Interior YZ row: ONLY px = 0 and px = 17 are border voxels!
                    uint oBits = opaqueRow[rowIdx];
                    {
                        int s0 = czSlotBase;
                        byte* bs = nbBlockSlabs[s0];
                        byte* ls = nbLightSlabs[s0];
                        int idx = zOffSrc | 15;
                        byte b = bs != null ? bs[idx] : (nbUniBlock[s0] == 255 ? missingBlock : nbUniBlock[s0]);
                        padBlocks[zOffPad] = b;
                        padLights[zOffPad] = ls != null ? ls[idx] : nbUniLight[s0];
                        if ((flagsPtr[b] & VoxelCatalog.FlagOpaque) != 0) oBits |= 1u;
                    }
                    {
                        int s2 = czSlotBase + 2;
                        byte* bs = nbBlockSlabs[s2];
                        byte* ls = nbLightSlabs[s2];
                        byte b = bs != null ? bs[zOffSrc] : (nbUniBlock[s2] == 255 ? missingBlock : nbUniBlock[s2]);
                        padBlocks[zOffPad + 17] = b;
                        padLights[zOffPad + 17] = ls != null ? ls[zOffSrc] : nbUniLight[s2];
                        if ((flagsPtr[b] & VoxelCatalog.FlagOpaque) != 0) oBits |= 1u << 17;
                    }
                    opaqueRow[rowIdx] = oBits;
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddQuadIndices(ref UnmanagedMeshList<uint> indices, uint b, int axis, bool positive, bool flipDiag)
    {
        bool forwardWinding = axis == 2 ? positive : !positive;
        if (forwardWinding)
        {
            if (!flipDiag)
            {
                indices.Add(b + 0); indices.Add(b + 1); indices.Add(b + 2);
                indices.Add(b + 0); indices.Add(b + 2); indices.Add(b + 3);
            }
            else
            {
                indices.Add(b + 1); indices.Add(b + 2); indices.Add(b + 3);
                indices.Add(b + 1); indices.Add(b + 3); indices.Add(b + 0);
            }
        }
        else
        {
            if (!flipDiag)
            {
                indices.Add(b + 0); indices.Add(b + 2); indices.Add(b + 1);
                indices.Add(b + 0); indices.Add(b + 3); indices.Add(b + 2);
            }
            else
            {
                indices.Add(b + 1); indices.Add(b + 3); indices.Add(b + 2);
                indices.Add(b + 1); indices.Add(b + 0); indices.Add(b + 3);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte AoToByte(int ao) => ao switch
    {
        0 => 128,
        1 => 178,
        2 => 220,
        _ => 255,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong PackGreedyKey(
        byte texSlice,
        int ao0, int ao1, int ao2, int ao3,
        int sky0, int sky1, int sky2, int sky3,
        int blk0, int blk1, int blk2, int blk3,
        byte tintCode, byte emit, byte cutout)
    {
        return (ulong)texSlice
            | ((ulong)(ao0 & 3) << 8)
            | ((ulong)(ao1 & 3) << 10)
            | ((ulong)(ao2 & 3) << 12)
            | ((ulong)(ao3 & 3) << 14)
            | ((ulong)(sky0 & 15) << 16)
            | ((ulong)(sky1 & 15) << 20)
            | ((ulong)(sky2 & 15) << 24)
            | ((ulong)(sky3 & 15) << 28)
            | ((ulong)(blk0 & 15) << 32)
            | ((ulong)(blk1 & 15) << 36)
            | ((ulong)(blk2 & 15) << 40)
            | ((ulong)(blk3 & 15) << 44)
            | ((ulong)tintCode << 48)
            | ((ulong)(emit & 1) << 56)
            | ((ulong)(cutout & 1) << 57)
            | (1UL << 63);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PadIndex(int px, int py, int pz) => py * PadArea + pz * Pad + px;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DecodeFaceCoords(int axis, int d, int u, int v, out int lx, out int ly, out int lz)
    {
        if (axis == 0) { lx = d; ly = v; lz = u; }
        else if (axis == 1) { lx = u; ly = d; lz = v; }
        else { lx = u; ly = v; lz = d; }
    }
}
