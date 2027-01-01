using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using XEngine.Jobs;

namespace XEngine.Dots.VoxelWorld;

/// <summary>Blittable terrain generation settings shared with parallel <see cref="TerrainGenJob"/> workers.</summary>
public struct VoxelWorldGenConfig
{
    public int Seed;
    public int SeaLevel;
    public byte EnableCaves;
    public byte EnableTrees;
    public byte EnableOres;
    /// <summary>
    /// When 1, generates a seamlessly connected 20-biome continental flight corridor along +Z
    /// (Plains -&gt; CherryGrove -&gt; Forest -&gt; AutumnWoods -&gt; BambooJungle -&gt; SwampMarsh -&gt;
    /// SavannaPlateau -&gt; Desert -&gt; DesertOasis -&gt; RedMesa -&gt; SaltFlats -&gt; MushroomIsland -&gt;
    /// CrystalHighlands -&gt; SnowTundra -&gt; IceSpikes -&gt; Alpine -&gt; VolcanicCaldera -&gt;
    /// AshenWasteland -&gt; AncientMossyRuins -&gt; DungeonRuins)
    /// populated with distinct blocks, flora, spires, ruins, and surface lighting.
    /// </summary>
    public byte ShowcaseBiomeCorridor;

    public static VoxelWorldGenConfig Default => new()
    {
        Seed = 133742,
        SeaLevel = VoxelCoords.SeaLevel,
        EnableCaves = 1,
        EnableTrees = 1,
        EnableOres = 1,
        ShowcaseBiomeCorridor = 0,
    };

    public static VoxelWorldGenConfig GliderCorridor => new()
    {
        Seed = 133742,
        SeaLevel = VoxelCoords.SeaLevel,
        EnableCaves = 1,
        EnableTrees = 1,
        EnableOres = 1,
        ShowcaseBiomeCorridor = 1,
    };
}

/// <summary>
/// 100% unmanaged, zero-allocation <see cref="IJobParallelFor"/> kernel that generates complete
/// 16x128x16 voxel columns in parallel using 8-wide AVX2 SIMD noise, up to 20 seamlessly blended biomes,
/// 3D subterranean caves, mineral veins, glowing crystal/magma formations, lakes, procedural trees/mushrooms/spikes,
/// and biome-specific surface lamps &amp; ruins.
/// </summary>
public unsafe struct TerrainGenJob : IJobParallelFor
{
    public VoxelColumnStorage** ColumnSlots;
    public int Count;
    public VoxelSlabPoolHandle Slabs;
    public VoxelWorldGenConfig Config;

    public void Execute(int index)
    {
        if ((uint)index >= (uint)Count) return;
        VoxelColumnStorage* col = ColumnSlots[index];
        if (col == null) return;

        int baseX = col->ChunkX << VoxelCoords.ChunkShift;
        int baseZ = col->ChunkZ << VoxelCoords.ChunkShift;
        int seed = Config.Seed;
        int sea = Config.SeaLevel;
        bool corridor = Config.ShowcaseBiomeCorridor != 0;

        byte* heightMap = stackalloc byte[VoxelCoords.ChunkArea];
        byte* biomeMap = stackalloc byte[VoxelCoords.ChunkArea];
        int* biomeCounts = stackalloc int[(int)VoxelBiome.Count];
        for (int b = 0; b < (int)VoxelBiome.Count; b++) biomeCounts[b] = 0;

        int maxTerrainY = sea;
        int minTerrainY = VoxelCoords.WorldHeight;

        // ---------------------------------------------------------------------
        // Stage 1: 8-wide AVX2 SIMD biome + continental + ridge heightmap (32 SIMD steps)
        // ---------------------------------------------------------------------
        float* hBuf = stackalloc float[8];
        float* tBuf = stackalloc float[8];
        float* mBuf = stackalloc float[8];
        float* rBuf = stackalloc float[8];
        float* dBuf = stackalloc float[8];

        for (int lz = 0; lz < VoxelCoords.ChunkSize; lz++)
        {
            Vector256<float> vz = Vector256.Create((float)(baseZ + lz));
            for (int lxBase = 0; lxBase < VoxelCoords.ChunkSize; lxBase += 8)
            {
                Vector256<float> vx = Vector256.Create((float)(baseX + lxBase)) + SimdVoxelNoise.LaneOffsets8;

                Vector256<float> temp = SimdVoxelNoise.Fbm2D_x8(vx, vz, seed + 17, 3, 0.0028f);
                Vector256<float> moist = SimdVoxelNoise.Fbm2D_x8(vx, vz, seed + 89, 3, 0.0028f);
                Vector256<float> cont = SimdVoxelNoise.Fbm2D_x8(vx, vz, seed + 211, 4, 0.0055f);
                Vector256<float> ridge = SimdVoxelNoise.Fbm2D_x8(vx, vz, seed + 409, 3, 0.0115f);
                Vector256<float> detail = SimdVoxelNoise.Fbm2D_x8(vx, vz, seed + 677, 2, 0.032f);

                Vector256.Store(temp, tBuf);
                Vector256.Store(moist, mBuf);
                Vector256.Store(cont, hBuf);
                Vector256.Store(ridge, rBuf);
                Vector256.Store(detail, dBuf);

                int rowOffset = lz << 4;
                for (int lane = 0; lane < 8; lane++)
                {
                    float t = tBuf[lane];
                    float m = mBuf[lane];
                    float c = hBuf[lane];
                    float rg = rBuf[lane];
                    float dt = dBuf[lane];

                    int wx = baseX + lxBase + lane;
                    int wz = baseZ + lz;
                    VoxelBiome biome = corridor
                        ? ClassifyCorridorBiome(wx, wz, t, m, c)
                        : ClassifyBiome(t, m, c);
                    biomeCounts[(int)biome]++;

                    float ridgeShape = 1f - MathF.Abs(rg * 2f - 1f);
                    ridgeShape *= ridgeShape;
                    float riverBand = MathF.Abs(rg - 0.50f);
                    float riverCarve = riverBand < 0.065f ? (1f - riverBand / 0.065f) * 10.5f : 0f;

                    float rawH;
                    if (corridor)
                    {
                        rawH = ComputeCorridorHeight(wx, wz, sea, t, m, c, ridgeShape, riverBand, riverCarve, dt);
                    }
                    else
                    {
                        float alpineW = Smoothstep(0.54f, 0.72f, c) * (1f - Smoothstep(0.52f, 0.68f, t));
                        float mesaW = Smoothstep(0.52f, 0.66f, t) * (1f - Smoothstep(0.46f, 0.60f, m)) * Smoothstep(0.44f, 0.60f, c);
                        float desertW = Smoothstep(0.58f, 0.72f, t) * (1f - Smoothstep(0.38f, 0.52f, m));
                        float forestW = Smoothstep(0.48f, 0.62f, m) * (1f - alpineW);

                        float baseTerrain = sea + 1.5f + (c - 0.47f) * 32f + (dt - 0.5f) * 5.5f;
                        float hillLift = forestW * (3.5f + ridgeShape * 7.5f);
                        float alpineLift = alpineW * (12f + ridgeShape * 36f + MathF.Max(0f, c - 0.54f) * 42f);
                        float duneWave = desertW * (MathF.Sin(wx * 0.08f + wz * 0.05f) * 3.0f);

                        rawH = baseTerrain + hillLift + alpineLift + duneWave - riverCarve * (1f - alpineW * 0.85f);
                        if (mesaW > 0.01f)
                        {
                            float mesaTarget = ComputeMesaHeight(sea, c, ridgeShape, dt) - riverCarve * 0.4f;
                            rawH += (mesaTarget - rawH) * mesaW;
                        }
                    }

                    int ih = Math.Clamp((int)MathF.Floor(rawH), 8, VoxelCoords.WorldHeight - 16);
                    int idx2d = rowOffset + lxBase + lane;
                    heightMap[idx2d] = (byte)ih;
                    biomeMap[idx2d] = (byte)biome;
                    if (ih > maxTerrainY) maxTerrainY = ih;
                    if (ih < minTerrainY) minTerrainY = ih;
                }
            }
        }

        // Dominant biome for column metadata & HUD
        byte primaryBiome = 0;
        int bestCount = -1;
        for (int b = 0; b < (int)VoxelBiome.Count; b++)
        {
            if (biomeCounts[b] > bestCount)
            {
                bestCount = biomeCounts[b];
                primaryBiome = (byte)b;
            }
        }
        col->PrimaryBiome = primaryBiome;
        Buffer.MemoryCopy(biomeMap, col->BiomeMap, VoxelCoords.ChunkArea, VoxelCoords.ChunkArea);

        // ---------------------------------------------------------------------
        // Stage 2: Allocate only needed non-air sub-chunks (leave sky uniform Air!)
        // ---------------------------------------------------------------------
        int featureHeadroom = Config.EnableTrees != 0 ? (corridor ? 17 : 9) : 2;
        int maxActiveY = Math.Min(VoxelCoords.WorldHeight - 1, maxTerrainY + featureHeadroom);
        int topActiveSy = maxActiveY >> VoxelCoords.ChunkShift;

        byte** blockSlabs = stackalloc byte*[VoxelCoords.ColumnSubChunks];
        for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
        {
            if (sy <= topActiveSy)
            {
                int slabId = col->BlockSlabIds[sy];
                if (slabId < 0)
                {
                    slabId = Slabs.AcquireBlockSlab(0, initializeMemory: true);
                    col->BlockSlabIds[sy] = slabId;
                }
                blockSlabs[sy] = Slabs.GetBlockSlabPtr(slabId);
            }
            else
            {
                if (col->BlockSlabIds[sy] >= 0)
                {
                    Slabs.ReleaseBlockSlab(col->BlockSlabIds[sy]);
                    col->BlockSlabIds[sy] = -1;
                }
                col->UniformBlock[sy] = (byte)VoxelId.Air;
                col->UniformLight[sy] = 0xF0;
                blockSlabs[sy] = null;
            }
        }

        // ---------------------------------------------------------------------
        // Stage 3: Strata fill + water/lava + ores + 8-wide AVX2 3D cave carving
        // ---------------------------------------------------------------------
        byte hasWater = 0;
        float* caveBuf = stackalloc float[8];

        for (int sy = 0; sy <= topActiveSy; sy++)
        {
            byte* slab = blockSlabs[sy];
            int yBase = sy << VoxelCoords.ChunkShift;

            for (int ly = 0; ly < VoxelCoords.ChunkSize; ly++)
            {
                int wy = yBase + ly;
                int yRowOff = ly << 8;

                if (wy > maxTerrainY && wy > sea)
                {
                    Unsafe.InitBlock(slab + yRowOff, 0, 256);
                    continue;
                }

                bool canCarveCaves = Config.EnableCaves != 0 && wy >= 6 && wy <= 54 && wy < maxTerrainY - 2;
                bool guaranteedCaveBand = canCarveCaves && wy < minTerrainY - 2;
                Vector256<float> vyCave = Vector256.Create((float)wy);

                for (int lz = 0; lz < VoxelCoords.ChunkSize; lz++)
                {
                    int zRow2d = lz << 4;
                    int zRow3d = yRowOff | (lz << 4);
                    Vector256<float> vzCave = Vector256.Create((float)(baseZ + lz));

                    for (int lxBase = 0; lxBase < VoxelCoords.ChunkSize; lxBase += 8)
                    {
                        bool anyCaveCandidate = guaranteedCaveBand;
                        if (canCarveCaves && !anyCaveCandidate)
                        {
                            byte* hRow = heightMap + zRow2d + lxBase;
                            for (int lane = 0; lane < 8; lane++)
                            {
                                if (wy < hRow[lane] - 2)
                                {
                                    anyCaveCandidate = true;
                                    break;
                                }
                            }
                        }
                        if (anyCaveCandidate)
                        {
                            Vector256<float> vxCave = Vector256.Create((float)(baseX + lxBase)) + SimdVoxelNoise.LaneOffsets8;
                            Vector256<float> cNoise = SimdVoxelNoise.Fbm3D_x8(vxCave, vyCave, vzCave, seed + 1901, 2, 0.055f);
                            Vector256.Store(cNoise, caveBuf);
                        }

                        for (int lane = 0; lane < 8; lane++)
                        {
                            int lx = lxBase + lane;
                            int idx2d = zRow2d + lx;
                            int surfH = heightMap[idx2d];
                            VoxelBiome biome = (VoxelBiome)biomeMap[idx2d];
                            byte block;

                            if (wy == 0 || (wy == 1 && (SimdVoxelNoise.Hash32(baseX + lx, wy, baseZ + lz, seed) & 1) == 0))
                            {
                                block = (byte)VoxelId.Bedrock;
                            }
                            else if (wy > surfH)
                            {
                                if (wy <= sea)
                                {
                                    if (biome == VoxelBiome.DungeonRuins || biome == VoxelBiome.VolcanicCaldera)
                                    {
                                        block = (byte)VoxelId.Lava;
                                        hasWater = 1;
                                    }
                                    else if ((biome == VoxelBiome.Alpine || biome == VoxelBiome.SnowTundra || biome == VoxelBiome.IceSpikes) && wy == sea)
                                    {
                                        block = biome == VoxelBiome.IceSpikes ? (byte)VoxelId.PackedIce : (byte)VoxelId.Ice;
                                    }
                                    else
                                    {
                                        block = (byte)VoxelId.Water;
                                        hasWater = 1;
                                    }
                                }
                                else
                                {
                                    block = (byte)VoxelId.Air;
                                }
                            }
                            else
                            {
                                if (anyCaveCandidate && wy < surfH - 2 && caveBuf[lane] > 0.675f)
                                {
                                    if (wy <= 7)
                                    {
                                        block = (byte)VoxelId.Lava;
                                        hasWater = 1;
                                    }
                                    else if (wy == 10 && caveBuf[lane] > 0.78f)
                                    {
                                        block = (byte)VoxelId.Glowstone;
                                    }
                                    else
                                    {
                                        block = (byte)VoxelId.Air;
                                    }
                                }
                                else
                                {
                                    block = SelectStrataBlock(baseX + lx, wy, baseZ + lz, surfH, sea, biome, seed, Config.EnableOres != 0);
                                }
                            }

                            slab[zRow3d + lx] = block;
                        }
                    }
                }
            }
        }

        // ---------------------------------------------------------------------
        // Stage 4: Deterministic border-safe Trees, Spires, Mushrooms, Flora & Lamps/Ruins
        // ---------------------------------------------------------------------
        if (Config.EnableTrees != 0)
        {
            PlaceTreesAndBiomeStructures(blockSlabs, heightMap, biomeMap, baseX, baseZ, sea, seed);
            PlaceBiomeVoxelFlora(blockSlabs, heightMap, biomeMap, baseX, baseZ, sea, seed);
        }
        if (corridor)
        {
            PlaceBiomeSurfaceLampsAndRuins(blockSlabs, heightMap, biomeMap, baseX, baseZ, sea, seed);
        }

        // ---------------------------------------------------------------------
        // Stage 5: Uniform compression (reclaim pure Air/Stone slabs) & SurfaceHeights
        // ---------------------------------------------------------------------
        byte dirtyMask = 0;
        for (int sy = 0; sy <= topActiveSy; sy++)
        {
            byte* slab = blockSlabs[sy];
            if (IsUniformSlab(slab, out byte uniformId))
            {
                Slabs.ReleaseBlockSlab(col->BlockSlabIds[sy]);
                col->BlockSlabIds[sy] = -1;
                col->UniformBlock[sy] = uniformId;
                blockSlabs[sy] = null;
                if (uniformId != (byte)VoxelId.Air)
                    dirtyMask |= (byte)(1 << sy);
            }
            else
            {
                dirtyMask |= (byte)(1 << sy);
            }
        }

        // Exact top solid surface height for O(1) mob & flora placement
        byte* flagsPtr = VoxelCatalog.FlagsPtr;
        int topCapY = (topActiveSy << 4) + 15;
        for (int lz = 0; lz < VoxelCoords.ChunkSize; lz++)
        {
            int zRow = lz << 4;
            for (int lx = 0; lx < VoxelCoords.ChunkSize; lx++)
            {
                int xz = zRow | lx;
                int startY = Math.Min(topCapY, heightMap[xz] + featureHeadroom);
                byte topY = 0;
                for (int wy = startY; wy >= 0; wy--)
                {
                    int sy = wy >> 4;
                    byte* slab = blockSlabs[sy];
                    byte b = slab == null ? col->UniformBlock[sy] : slab[((wy & 15) << 8) | xz];
                    if ((flagsPtr[b] & VoxelCatalog.FlagSolid) != 0)
                    {
                        topY = (byte)wy;
                        break;
                    }
                }
                col->SurfaceHeights[xz] = topY;
            }
        }

        col->HasWater = hasWater;
        col->DirtySubMask = dirtyMask;
        col->LightDirty = 1;
        col->State = ColumnGenState.Generated;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float BandWeight(float z, float start, float end)
        => Smoothstep(start - 18f, start + 18f, z) * (1f - Smoothstep(end - 18f, end + 18f, z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static VoxelBiome ClassifyBiome(float temp, float moist, float cont)
    {
        if (cont > 0.63f && temp < 0.56f) return VoxelBiome.Alpine;
        if (temp > 0.64f && moist < 0.44f) return VoxelBiome.Desert;
        if (temp > 0.56f && moist < 0.54f && cont > 0.46f) return VoxelBiome.RedMesa;
        if (moist > 0.53f) return VoxelBiome.Forest;
        return VoxelBiome.Plains;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static VoxelBiome ClassifyCorridorBiome(int wx, int wz, float temp, float moist, float cont)
    {
        // Seamless 20-biome continental flight corridor spanning Z = -20 .. +2000 (~100m per environment)
        // with natural noise-warped coastlines & organic biome borders!
        float zWarped = wz + (temp - 0.5f) * 34f + (cont - 0.5f) * 20f;
        if (zWarped < 100f) return VoxelBiome.Plains;
        if (zWarped < 200f) return VoxelBiome.CherryGrove;
        if (zWarped < 300f) return VoxelBiome.Forest;
        if (zWarped < 400f) return VoxelBiome.AutumnWoods;
        if (zWarped < 500f) return VoxelBiome.BambooJungle;
        if (zWarped < 600f) return VoxelBiome.SwampMarsh;
        if (zWarped < 700f) return VoxelBiome.SavannaPlateau;
        if (zWarped < 800f) return VoxelBiome.Desert;
        if (zWarped < 900f) return VoxelBiome.DesertOasis;
        if (zWarped < 1000f) return VoxelBiome.RedMesa;
        if (zWarped < 1100f) return VoxelBiome.SaltFlats;
        if (zWarped < 1200f) return VoxelBiome.MushroomIsland;
        if (zWarped < 1300f) return VoxelBiome.CrystalHighlands;
        if (zWarped < 1400f) return VoxelBiome.SnowTundra;
        if (zWarped < 1500f) return VoxelBiome.IceSpikes;
        if (zWarped < 1600f) return VoxelBiome.Alpine;
        if (zWarped < 1700f) return VoxelBiome.VolcanicCaldera;
        if (zWarped < 1800f) return VoxelBiome.AshenWasteland;
        if (zWarped < 1900f) return VoxelBiome.AncientMossyRuins;
        return VoxelBiome.DungeonRuins;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ComputeCorridorHeight(
        int wx, int wz, int sea, float t, float m, float c,
        float ridgeShape, float riverBand, float riverCarve, float dt)
    {
        float z = wz + (t - 0.5f) * 34f + (c - 0.5f) * 20f;

        float cherryW = BandWeight(z, 100f, 200f);
        float forestW = BandWeight(z, 200f, 400f);
        float bambooW = BandWeight(z, 400f, 500f);
        float swampW = BandWeight(z, 500f, 600f);
        float savannaW = BandWeight(z, 600f, 700f);
        float desertW = BandWeight(z, 700f, 800f);
        float oasisW = BandWeight(z, 800f, 900f);
        float mesaW = BandWeight(z, 900f, 1000f);
        float saltW = BandWeight(z, 1000f, 1100f);
        float mushW = BandWeight(z, 1100f, 1200f);
        float crystalW = BandWeight(z, 1200f, 1300f);
        float snowW = BandWeight(z, 1300f, 1500f);
        float alpineW = BandWeight(z, 1500f, 1600f);
        float volcanoW = BandWeight(z, 1600f, 1700f);
        float ashW = BandWeight(z, 1700f, 1800f);
        float mossyW = BandWeight(z, 1800f, 1900f);
        float dungeonW = Smoothstep(1882f, 1918f, z);

        // Smooth rolling continental foundation (keeps aerial glide serene without harsh cliffs!)
        float rawH = sea + 3.0f + (c - 0.48f) * 18f + (dt - 0.5f) * 3.8f;

        rawH += cherryW * (2.5f + ridgeShape * 5.0f);
        rawH += forestW * (3.0f + ridgeShape * 6.0f);
        rawH += bambooW * (4.0f + ridgeShape * 9.0f);
        rawH += savannaW * (5.5f + MathF.Floor(ridgeShape * 2.5f) * 2.4f);
        rawH += desertW * (MathF.Sin(wx * 0.075f + wz * 0.045f) * 3.8f + MathF.Cos(wx * 0.03f - wz * 0.06f) * 2.4f);
        rawH += mushW * (3.5f + ridgeShape * 8.0f);
        rawH += crystalW * (4.5f + ridgeShape * 11.0f);
        rawH += snowW * (2.5f + ridgeShape * 5.5f);
        rawH += alpineW * (9.0f + ridgeShape * 20.0f + MathF.Max(0f, c - 0.45f) * 14f);
        rawH += ashW * (MathF.Sin(wx * 0.055f - wz * 0.04f) * 4.2f + ridgeShape * 5.5f);
        rawH += mossyW * (3.5f + ridgeShape * 7.0f);

        // Volcanic caldera: high basalt rim enclosing sunken glowing lava channels
        if (volcanoW > 0.01f)
        {
            float lavaDip = riverBand < 0.12f ? (1f - riverBand / 0.12f) * 14f : 0f;
            rawH += volcanoW * (6.5f + ridgeShape * 13.0f - lavaDip);
        }

        // Dungeon canyon shelves with glowing lava moat rivers
        if (dungeonW > 0.01f)
        {
            float lavaCarve = riverBand < 0.095f ? (1f - riverBand / 0.095f) * 13f : 0f;
            rawH += dungeonW * (4.0f + MathF.Floor(ridgeShape * 3f) * 2.6f - lavaCarve);
        }

        // Lowland / basin biomes smoothly flatten near sea level for scenic water mirrors & lagoons!
        if (swampW > 0.01f)
        {
            float swampTarget = sea + 0.3f + (dt - 0.5f) * 4.2f + (c - 0.5f) * 4.5f;
            rawH += (swampTarget - rawH) * swampW;
        }
        if (oasisW > 0.01f)
        {
            float lagoon = MathF.Sin(wx * 0.042f) * MathF.Cos(wz * 0.045f) * 5.2f;
            float oasisTarget = sea + 1.0f + lagoon + (dt - 0.5f) * 2.4f;
            rawH += (oasisTarget - rawH) * oasisW;
        }
        if (saltW > 0.01f)
        {
            // Ultra-flat crystalline mirror plain with shallow turquoise brine pools!
            float brineDip = (m > 0.56f) ? -1.4f : 0.8f;
            float saltTarget = sea + 0.8f + brineDip + (dt - 0.5f) * 0.9f;
            rawH += (saltTarget - rawH) * saltW;
        }
        if (mesaW > 0.01f)
        {
            float mesaTarget = ComputeMesaHeight(sea, c, ridgeShape, dt) - riverCarve * 0.35f;
            rawH += (mesaTarget - rawH) * mesaW;
        }

        // Carve scenic winding rivers everywhere except salt flats, oasis, volcano & alpine peaks
        float riverMask = Math.Clamp(1f - saltW - oasisW * 0.7f - alpineW * 0.85f - volcanoW * 0.8f - dungeonW * 0.75f, 0f, 1f);
        rawH -= riverCarve * riverMask;
        return rawH;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ComputeMesaHeight(int sea, float cont, float ridgeShape, float detail)
    {
        float raw = sea + 4f + (cont - 0.32f) * 34f + ridgeShape * 13f;
        float step = MathF.Floor((raw - sea) / 6f) * 6f;
        float frac = ((raw - sea) / 6f) - MathF.Floor((raw - sea) / 6f);
        float blend = frac > 0.72f ? (frac - 0.72f) / 0.28f : 0f;
        return sea + step + blend * 6f + (detail - 0.5f) * 2.0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte SelectStrataBlock(
        int wx, int wy, int wz, int surfH, int sea, VoxelBiome biome, int seed, bool enableOres)
    {
        int depth = surfH - wy;
        if (depth == 0)
        {
            if (surfH <= sea + 1 && biome is VoxelBiome.Plains or VoxelBiome.Forest or VoxelBiome.CherryGrove
                or VoxelBiome.AutumnWoods or VoxelBiome.SavannaPlateau or VoxelBiome.DesertOasis)
                return (byte)VoxelId.Sand;

            uint sh = SimdVoxelNoise.Hash32(wx, wy, wz, seed + 6131);
            return biome switch
            {
                VoxelBiome.Plains or VoxelBiome.Forest or VoxelBiome.SavannaPlateau or VoxelBiome.DesertOasis => (byte)VoxelId.Grass,
                VoxelBiome.CherryGrove => (sh & 3) == 0 ? (byte)VoxelId.Grass : (byte)VoxelId.CherryPetalGrass,
                VoxelBiome.AutumnWoods => (sh & 3) == 0 ? (byte)VoxelId.Grass : (byte)VoxelId.AutumnLeafLitter,
                VoxelBiome.BambooJungle => (sh & 3) == 0 ? (byte)VoxelId.MossBlock : (byte)VoxelId.Grass,
                VoxelBiome.SwampMarsh => (sh & 3) == 0 ? (byte)VoxelId.MossBlock : ((sh & 1) == 0 ? (byte)VoxelId.SwampMud : (byte)VoxelId.Grass),
                VoxelBiome.Desert => (byte)VoxelId.Sand,
                VoxelBiome.RedMesa => (byte)VoxelId.RedMesaClay,
                VoxelBiome.SaltFlats => ((sh & 7) == 0) ? (byte)VoxelId.PinkSaltBlock : (byte)VoxelId.SaltCrust,
                VoxelBiome.MushroomIsland => (byte)VoxelId.Mycelium,
                VoxelBiome.CrystalHighlands => (sh & 7) switch
                {
                    0 or 1 => (byte)VoxelId.AmethystBlock,
                    2 => (byte)VoxelId.DeepSlate,
                    _ => (byte)VoxelId.Basalt,
                },
                VoxelBiome.SnowTundra => (byte)VoxelId.Snow,
                VoxelBiome.IceSpikes => (sh & 7) == 0 ? (byte)VoxelId.PackedIce : (byte)VoxelId.Snow,
                VoxelBiome.Alpine => wy >= 62 ? (byte)VoxelId.Snow : (wy >= 54 ? (byte)VoxelId.Stone : (byte)VoxelId.Snow),
                VoxelBiome.VolcanicCaldera => (sh & 15) switch
                {
                    0 or 1 => (byte)VoxelId.MagmaRock,
                    2 => (byte)VoxelId.Obsidian,
                    _ => (byte)VoxelId.Basalt,
                },
                VoxelBiome.AshenWasteland => (sh & 7) == 0 ? (byte)VoxelId.Basalt : (byte)VoxelId.VolcanicAsh,
                VoxelBiome.AncientMossyRuins => (sh & 7) switch
                {
                    0 or 1 => (byte)VoxelId.MossyStoneBrick,
                    2 or 3 => (byte)VoxelId.MossBlock,
                    _ => (byte)VoxelId.Grass,
                },
                VoxelBiome.DungeonRuins => (sh & 7) switch
                {
                    0 => (byte)VoxelId.Brick,
                    1 or 2 => (byte)VoxelId.Cobblestone,
                    _ => (byte)VoxelId.DeepSlate,
                },
                _ => (byte)VoxelId.Grass,
            };
        }

        if (depth <= 3)
        {
            return biome switch
            {
                VoxelBiome.Desert or VoxelBiome.DesertOasis => (byte)VoxelId.Sand,
                VoxelBiome.RedMesa => ((wy & 3) == 0 ? (byte)VoxelId.TerracottaBand : (byte)VoxelId.OchreMesaClay),
                VoxelBiome.SaltFlats => (byte)VoxelId.Sandstone,
                VoxelBiome.CrystalHighlands => (wy & 1) == 0 ? (byte)VoxelId.Basalt : (byte)VoxelId.DeepSlate,
                VoxelBiome.Alpine => wy >= 66 ? (byte)VoxelId.Snow : (byte)VoxelId.Stone,
                VoxelBiome.SnowTundra or VoxelBiome.IceSpikes => depth == 1 ? (byte)VoxelId.Snow : (byte)VoxelId.Dirt,
                VoxelBiome.VolcanicCaldera => (wy & 3) == 0 ? (byte)VoxelId.Obsidian : (byte)VoxelId.Basalt,
                VoxelBiome.AshenWasteland => depth == 1 ? (byte)VoxelId.VolcanicAsh : (byte)VoxelId.Basalt,
                VoxelBiome.SwampMarsh => (byte)VoxelId.SwampMud,
                VoxelBiome.AncientMossyRuins => depth == 1 ? (byte)VoxelId.MossyStoneBrick : (byte)VoxelId.Cobblestone,
                VoxelBiome.DungeonRuins => (wy & 1) == 0 ? (byte)VoxelId.DeepSlate : (byte)VoxelId.Cobblestone,
                _ => (byte)VoxelId.Dirt,
            };
        }

        if ((biome == VoxelBiome.Desert || biome == VoxelBiome.DesertOasis) && depth <= 7)
            return (byte)VoxelId.Sandstone;

        if (biome == VoxelBiome.RedMesa && wy >= sea - 4)
        {
            int band = wy % 7;
            if (band == 0 || band == 1) return (byte)VoxelId.RedMesaClay;
            if (band == 2 || band == 3) return (byte)VoxelId.OchreMesaClay;
            if (band == 4) return (byte)VoxelId.TerracottaBand;
        }

        if (wy <= 14)
        {
            if (enableOres)
            {
                uint h = SimdVoxelNoise.Hash32(wx, wy, wz, seed + 4409);
                if ((h & 255) == 0 && wy <= 12) return (byte)VoxelId.DiamondOre;
                if ((h & 127) == 1) return (byte)VoxelId.GoldOre;
                if ((h & 95) == 3) return (byte)VoxelId.RedstoneOre;
                if ((h & 255) == 4 && biome == VoxelBiome.Alpine) return (byte)VoxelId.EmeraldOre;
                if ((h & 63) == 2) return (byte)VoxelId.Glowstone;
            }
            return (byte)VoxelId.DeepSlate;
        }

        if (enableOres && wy < 46)
        {
            uint h = SimdVoxelNoise.Hash32(wx, wy, wz, seed + 3571);
            if ((h & 63) == 0) return (byte)VoxelId.CoalOre;
            if ((h & 95) == 1 && wy < 38) return (byte)VoxelId.IronOre;
            if ((h & 191) == 2 && wy < 24) return (byte)VoxelId.GoldOre;
            if ((h & 255) == 5 && wy < 28 && biome == VoxelBiome.Alpine) return (byte)VoxelId.EmeraldOre;
            if ((h & 255) == 3 && wy < 34) return (byte)VoxelId.Gravel;
        }

        return (byte)VoxelId.Stone;
    }

    private static void PlaceTreesAndBiomeStructures(
        byte** blockSlabs,
        byte* heightMap,
        byte* biomeMap,
        int baseX,
        int baseZ,
        int sea,
        int seed)
    {
        for (int lz = 2; lz <= 13; lz += 3)
        {
            for (int lx = 2; lx <= 13; lx += 3)
            {
                uint h = SimdVoxelNoise.Hash32(baseX + lx, 91, baseZ + lz, seed + 7717);
                int ox = lx + (int)(h & 1);
                int oz = lz + (int)((h >> 1) & 1);
                if (ox > 13 || oz > 13) continue;

                int idx2d = (oz << 4) | ox;
                int surfY = heightMap[idx2d];
                if (surfY <= sea || surfY >= VoxelCoords.WorldHeight - 17) continue;

                VoxelBiome biome = (VoxelBiome)biomeMap[idx2d];
                uint roll = (h >> 4) & 255;

                switch (biome)
                {
                    case VoxelBiome.Plains:
                        if (surfY > sea + 1 && roll < 10)
                            StampTree(blockSlabs, ox, surfY + 1, oz, 4 + (int)((h >> 14) & 1), VoxelId.OakLog, VoxelId.OakLeaves);
                        break;

                    case VoxelBiome.CherryGrove:
                        if (surfY > sea + 1 && roll < 44)
                            StampCherryTree(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 14) & 2));
                        break;

                    case VoxelBiome.Forest:
                        if (surfY > sea + 1 && roll < 52)
                        {
                            bool birch = ((h >> 12) & 3) == 0;
                            StampTree(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 14) & 2),
                                birch ? VoxelId.BirchLog : VoxelId.OakLog,
                                birch ? VoxelId.BirchLeaves : VoxelId.OakLeaves);
                        }
                        break;

                    case VoxelBiome.AutumnWoods:
                        if (surfY > sea + 1 && roll < 48)
                        {
                            VoxelId autumnLeaf = ((h >> 12) % 3) switch
                            {
                                0 => VoxelId.AutumnLeavesOrange,
                                1 => VoxelId.AutumnLeavesRed,
                                _ => VoxelId.AutumnLeavesGold,
                            };
                            StampTree(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 14) & 2), VoxelId.OakLog, autumnLeaf);
                        }
                        break;

                    case VoxelBiome.BambooJungle:
                        if (surfY > sea + 1)
                        {
                            if (roll < 72)
                            {
                                // Towering segmented Emerald Bamboo cluster!
                                int bh = 7 + (int)((h >> 12) & 5);
                                for (int dy = 0; dy < bh; dy++)
                                    SetLocalVoxel(blockSlabs, ox, surfY + 1 + dy, oz, (byte)VoxelId.BambooStalk);
                                SetLocalVoxelIfAir(blockSlabs, ox + 1, surfY + bh - 1, oz, (byte)VoxelId.JungleLeaves);
                                SetLocalVoxelIfAir(blockSlabs, ox - 1, surfY + bh - 2, oz, (byte)VoxelId.JungleLeaves);
                            }
                            else if (roll < 102)
                            {
                                StampTree(blockSlabs, ox, surfY + 1, oz, 6 + (int)((h >> 14) & 3), VoxelId.JungleLog, VoxelId.JungleLeaves);
                            }
                        }
                        break;

                    case VoxelBiome.SwampMarsh:
                        if (roll < 36)
                            StampWillowTree(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 14) & 1));
                        break;

                    case VoxelBiome.SavannaPlateau:
                        if (surfY > sea + 1 && roll < 28)
                            StampAcaciaTree(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 14) & 2));
                        break;

                    case VoxelBiome.Desert:
                        if (surfY > sea + 1 && roll < 14)
                        {
                            int cactusH = 2 + (int)((h >> 12) & 2);
                            for (int dy = 0; dy < cactusH; dy++)
                                SetLocalVoxel(blockSlabs, ox, surfY + 1 + dy, oz, (byte)VoxelId.Cactus);
                        }
                        break;

                    case VoxelBiome.DesertOasis:
                        if (roll < 34)
                            StampPalmTree(blockSlabs, ox, surfY + 1, oz, 6 + (int)((h >> 14) & 2), ((h >> 16) & 3));
                        break;

                    case VoxelBiome.SaltFlats:
                        if (roll < 18 && ox >= 3 && ox <= 12 && oz >= 3 && oz <= 12)
                            StampSpire(blockSlabs, ox, surfY + 1, oz, 4 + (int)((h >> 12) & 4),
                                ((h >> 15) & 1) == 0 ? VoxelId.SaltCrust : VoxelId.PinkSaltBlock, VoxelId.PinkSaltBlock);
                        break;

                    case VoxelBiome.MushroomIsland:
                        if (surfY > sea + 1 && roll < 38 && ox >= 3 && ox <= 12 && oz >= 3 && oz <= 12)
                            StampGiantMushroom(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 14) & 3), red: ((h >> 12) & 1) == 0);
                        break;

                    case VoxelBiome.CrystalHighlands:
                        if (surfY > sea + 1 && roll < 42 && ox >= 3 && ox <= 12 && oz >= 3 && oz <= 12)
                        {
                            bool cyan = ((h >> 12) & 2) == 0;
                            StampSpire(blockSlabs, ox, surfY + 1, oz, 6 + (int)((h >> 13) & 5),
                                cyan ? VoxelId.AmethystBlock : VoxelId.AmethystBlock,
                                cyan ? VoxelId.CyanCrystal : VoxelId.AmethystCrystal);
                        }
                        break;

                    case VoxelBiome.SnowTundra:
                    case VoxelBiome.Alpine:
                        if (surfY > sea + 1 && surfY < 72 && roll < 22)
                            StampPine(blockSlabs, ox, surfY + 1, oz, 6 + (int)((h >> 14) & 2));
                        break;

                    case VoxelBiome.IceSpikes:
                        if (roll < 34 && ox >= 3 && ox <= 12 && oz >= 3 && oz <= 12)
                            StampSpire(blockSlabs, ox, surfY + 1, oz, 8 + (int)((h >> 12) & 7), VoxelId.PackedIce, VoxelId.BlueIce);
                        break;

                    case VoxelBiome.VolcanicCaldera:
                        if (surfY > sea + 1 && roll < 26 && ox >= 3 && ox <= 12 && oz >= 3 && oz <= 12)
                            StampSpire(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 12) & 5), VoxelId.Basalt, VoxelId.MagmaRock);
                        break;

                    case VoxelBiome.AshenWasteland:
                        if (surfY > sea + 1 && roll < 24 && ox >= 3 && ox <= 12 && oz >= 3 && oz <= 12)
                            StampSpire(blockSlabs, ox, surfY + 1, oz, 6 + (int)((h >> 12) & 6), VoxelId.Obsidian, VoxelId.Obsidian);
                        break;

                    case VoxelBiome.AncientMossyRuins:
                        if (surfY > sea + 1 && roll < 24)
                            StampTree(blockSlabs, ox, surfY + 1, oz, 5 + (int)((h >> 14) & 2), VoxelId.OakLog, VoxelId.OakLeaves);
                        break;
                }
            }
        }
    }

    private static void PlaceBiomeVoxelFlora(
        byte** blockSlabs,
        byte* heightMap,
        byte* biomeMap,
        int baseX,
        int baseZ,
        int sea,
        int seed)
    {
        for (int lz = 1; lz <= 14; lz++)
        {
            for (int lx = 1; lx <= 14; lx++)
            {
                int idx2d = (lz << 4) | lx;
                int surfY = heightMap[idx2d];
                if (surfY < sea || surfY >= VoxelCoords.WorldHeight - 4) continue;

                uint h = SimdVoxelNoise.Hash32(baseX + lx, surfY, baseZ + lz, seed + 12377);
                uint roll = h & 255;

                if (surfY == sea + 1 && roll < 18)
                {
                    bool nearWater = heightMap[(lz << 4) | (lx - 1)] < sea
                        || heightMap[(lz << 4) | (lx + 1)] < sea
                        || heightMap[((lz - 1) << 4) | lx] < sea
                        || heightMap[((lz + 1) << 4) | lx] < sea;
                    if (nearWater)
                    {
                        int caneH = 2 + (int)((h >> 8) & 1);
                        for (int dy = 1; dy <= caneH; dy++)
                            SetLocalVoxelIfAir(blockSlabs, lx, surfY + dy, lz, (byte)VoxelId.SugarCane);
                        continue;
                    }
                }

                if (surfY <= sea + 1) continue;
                VoxelBiome biome = (VoxelBiome)biomeMap[idx2d];

                if (biome == VoxelBiome.Plains || biome == VoxelBiome.CherryGrove || biome == VoxelBiome.DesertOasis)
                {
                    if (roll < 24) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.TallGrass);
                    else if (roll < 29) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.Poppy);
                    else if (roll < 33) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.Dandelion);
                    else if (roll < 36) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.BlueOrchid);
                }
                else if (biome == VoxelBiome.Forest || biome == VoxelBiome.AutumnWoods || biome == VoxelBiome.BambooJungle || biome == VoxelBiome.SwampMarsh)
                {
                    if (roll < 20) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.TallGrass);
                    else if (roll < 25) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.RedMushroom);
                    else if (roll < 28) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.BlueOrchid);
                }
                else if (biome == VoxelBiome.MushroomIsland)
                {
                    if (roll < 16) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.RedMushroom);
                }
                else if (biome == VoxelBiome.SavannaPlateau)
                {
                    if (roll < 24) SetLocalVoxelIfAir(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.TallGrass);
                }
            }
        }
    }

    private static void PlaceBiomeSurfaceLampsAndRuins(
        byte** blockSlabs,
        byte* heightMap,
        byte* biomeMap,
        int baseX,
        int baseZ,
        int sea,
        int seed)
    {
        uint ch = SimdVoxelNoise.Hash32(baseX >> 4, 313, baseZ >> 4, seed + 19001);
        int lx = 4 + (int)(ch & 7);
        int lz = 4 + (int)((ch >> 3) & 7);
        int idx2d = (lz << 4) | lx;
        int surfY = heightMap[idx2d];
        if (surfY <= sea + 1 || surfY >= VoxelCoords.WorldHeight - 12) return;

        VoxelBiome biome = (VoxelBiome)biomeMap[idx2d];
        uint roll = (ch >> 8) & 15;

        switch (biome)
        {
            case VoxelBiome.Plains:
            case VoxelBiome.Forest:
            case VoxelBiome.AutumnWoods:
            case VoxelBiome.SavannaPlateau:
            case VoxelBiome.BambooJungle:
                if (roll < 5)
                {
                    // Tasteful roadside Lantern Post (stays subtle by day, glows warmly at night!)
                    SetLocalVoxel(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.Cobblestone);
                    SetLocalVoxel(blockSlabs, lx, surfY + 2, lz, (byte)VoxelId.OakFence);
                    SetLocalVoxel(blockSlabs, lx, surfY + 3, lz, (byte)VoxelId.OakFence);
                    SetLocalVoxel(blockSlabs, lx, surfY + 4, lz, (byte)VoxelId.Lantern);
                }
                break;

            case VoxelBiome.CherryGrove:
                if (roll < 6 && lx <= 10)
                {
                    // Mini Sakura Red-Wood Shrine Arch with hanging lantern
                    for (int dy = 1; dy <= 4; dy++)
                    {
                        SetLocalVoxel(blockSlabs, lx, surfY + dy, lz, (byte)VoxelId.Brick);
                        SetLocalVoxel(blockSlabs, lx + 3, surfY + dy, lz, (byte)VoxelId.Brick);
                    }
                    for (int dx = -1; dx <= 4; dx++)
                        SetLocalVoxel(blockSlabs, lx + dx, surfY + 4, lz, (byte)VoxelId.Brick);
                    SetLocalVoxel(blockSlabs, lx + 1, surfY + 3, lz, (byte)VoxelId.Lantern);
                }
                break;

            case VoxelBiome.SwampMarsh:
                if (roll < 6)
                {
                    SetLocalVoxel(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.OakLog);
                    SetLocalVoxel(blockSlabs, lx, surfY + 2, lz, (byte)VoxelId.OakFence);
                    SetLocalVoxel(blockSlabs, lx, surfY + 3, lz, (byte)VoxelId.Lantern);
                }
                break;

            case VoxelBiome.Desert:
            case VoxelBiome.DesertOasis:
                if (roll < 6)
                {
                    int h = 3 + (int)(roll & 1);
                    for (int dy = 1; dy <= h; dy++)
                        SetLocalVoxel(blockSlabs, lx, surfY + dy, lz, (byte)VoxelId.Sandstone);
                    SetLocalVoxel(blockSlabs, lx, surfY + h + 1, lz, (byte)VoxelId.Lantern);
                }
                break;

            case VoxelBiome.RedMesa:
            case VoxelBiome.SaltFlats:
                if (roll < 5)
                {
                    SetLocalVoxel(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.OakLog);
                    SetLocalVoxel(blockSlabs, lx, surfY + 2, lz, (byte)VoxelId.OakFence);
                    SetLocalVoxel(blockSlabs, lx, surfY + 3, lz, (byte)VoxelId.Lantern);
                }
                break;

            case VoxelBiome.MushroomIsland:
                if (roll < 6)
                {
                    // Glowing fungal spore beacon
                    SetLocalVoxel(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.MushroomStem);
                    SetLocalVoxel(blockSlabs, lx, surfY + 2, lz, (byte)VoxelId.Glowstone);
                }
                break;

            case VoxelBiome.CrystalHighlands:
                if (roll < 9)
                {
                    SetLocalVoxel(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.AmethystBlock);
                    SetLocalVoxel(blockSlabs, lx, surfY + 2, lz, (roll & 1) == 0 ? (byte)VoxelId.CyanCrystal : (byte)VoxelId.AmethystCrystal);
                }
                break;

            case VoxelBiome.SnowTundra:
            case VoxelBiome.IceSpikes:
            case VoxelBiome.Alpine:
                if (roll < 9)
                {
                    SetLocalVoxel(blockSlabs, lx, surfY + 1, lz, (byte)VoxelId.Cobblestone);
                    SetLocalVoxel(blockSlabs, lx, surfY + 2, lz, (byte)VoxelId.Cobblestone);
                    SetLocalVoxel(blockSlabs, lx, surfY + 3, lz, (byte)VoxelId.OakFence);
                    SetLocalVoxel(blockSlabs, lx, surfY + 4, lz, (byte)VoxelId.Lantern);
                    if (lx + 2 <= 14)
                    {
                        int sy2 = heightMap[(lz << 4) | (lx + 2)];
                        if (sy2 > sea)
                        {
                            SetLocalVoxel(blockSlabs, lx + 2, sy2, lz, (byte)VoxelId.Cobblestone);
                            SetLocalVoxel(blockSlabs, lx + 2, sy2 + 1, lz, (byte)VoxelId.Campfire);
                        }
                    }
                }
                break;

            case VoxelBiome.VolcanicCaldera:
            case VoxelBiome.AshenWasteland:
                if (roll < 9)
                {
                    // Smoldering Basalt / Obsidian Fire Brazier!
                    for (int dy = 1; dy <= 3; dy++)
                        SetLocalVoxel(blockSlabs, lx, surfY + dy, lz, biome == VoxelBiome.VolcanicCaldera ? (byte)VoxelId.Basalt : (byte)VoxelId.Obsidian);
                    SetLocalVoxel(blockSlabs, lx, surfY + 4, lz, (byte)VoxelId.Campfire);
                    SetLocalVoxelIfAir(blockSlabs, lx + 1, surfY + 2, lz, (byte)VoxelId.TorchWallPosX);
                    SetLocalVoxelIfAir(blockSlabs, lx - 1, surfY + 2, lz, (byte)VoxelId.TorchWallNegX);
                }
                break;

            case VoxelBiome.AncientMossyRuins:
                if (roll < 11 && lx <= 10)
                {
                    // Overgrown Mossy Stone Brick Temple Arch & Glowing Altar!
                    int archH = 5 + (int)((ch >> 12) & 1);
                    for (int dy = 1; dy <= archH; dy++)
                    {
                        SetLocalVoxel(blockSlabs, lx, surfY + dy, lz, (byte)VoxelId.MossyStoneBrick);
                        SetLocalVoxel(blockSlabs, lx + 4, surfY + dy, lz, (byte)VoxelId.MossyStoneBrick);
                    }
                    for (int dx = 0; dx <= 4; dx++)
                        SetLocalVoxel(blockSlabs, lx + dx, surfY + archH, lz, (dx & 1) == 0 ? (byte)VoxelId.MossyStoneBrick : (byte)VoxelId.MossBlock);
                    SetLocalVoxel(blockSlabs, lx + 2, surfY + archH - 1, lz, (byte)VoxelId.Lantern);
                    SetLocalVoxel(blockSlabs, lx + 2, surfY + 1, lz, (byte)VoxelId.Campfire);
                }
                break;

            case VoxelBiome.DungeonRuins:
                if (roll < 13)
                {
                    bool makeArch = (roll & 1) == 0 && lx >= 4 && lx <= 10;
                    if (makeArch)
                    {
                        int archH = 5 + (int)((ch >> 12) & 1);
                        for (int dy = 1; dy <= archH; dy++)
                        {
                            VoxelId pillar = (dy & 1) == 0 ? VoxelId.Brick : VoxelId.Cobblestone;
                            SetLocalVoxel(blockSlabs, lx, surfY + dy, lz, (byte)pillar);
                            SetLocalVoxel(blockSlabs, lx + 4, surfY + dy, lz, (byte)pillar);
                        }
                        for (int dx = 0; dx <= 4; dx++)
                            SetLocalVoxel(blockSlabs, lx + dx, surfY + archH, lz, (byte)VoxelId.DeepSlate);
                        SetLocalVoxel(blockSlabs, lx, surfY + archH + 1, lz, (byte)VoxelId.Campfire);
                        SetLocalVoxel(blockSlabs, lx + 4, surfY + archH + 1, lz, (byte)VoxelId.Campfire);
                        SetLocalVoxel(blockSlabs, lx + 2, surfY + archH - 1, lz, (byte)VoxelId.Lantern);
                        SetLocalVoxelIfAir(blockSlabs, lx + 1, surfY + 3, lz, (byte)VoxelId.TorchWallPosX);
                        SetLocalVoxelIfAir(blockSlabs, lx + 3, surfY + 3, lz, (byte)VoxelId.TorchWallNegX);
                        SetLocalVoxel(blockSlabs, lx + 2, surfY, lz, (byte)VoxelId.Glowstone);
                    }
                    else
                    {
                        for (int dy = 1; dy <= 4; dy++)
                            SetLocalVoxel(blockSlabs, lx, surfY + dy, lz, dy == 2 ? (byte)VoxelId.RedstoneOre : (byte)VoxelId.Brick);
                        SetLocalVoxel(blockSlabs, lx, surfY + 5, lz, (byte)VoxelId.Campfire);
                        SetLocalVoxelIfAir(blockSlabs, lx + 1, surfY + 3, lz, (byte)VoxelId.TorchWallPosX);
                        SetLocalVoxelIfAir(blockSlabs, lx - 1, surfY + 3, lz, (byte)VoxelId.TorchWallNegX);
                    }
                }
                break;
        }
    }

    // =========================================================================
    // Biome Signature Procedural Trees, Giant Mushrooms, Palms & Crystal/Ice Spires
    // =========================================================================

    private static void StampTree(byte** blockSlabs, int lx, int baseY, int lz, int trunkH, VoxelId log, VoxelId leaves)
    {
        for (int dy = 0; dy < trunkH; dy++)
            SetLocalVoxel(blockSlabs, lx, baseY + dy, lz, (byte)log);

        int crownBase = baseY + trunkH - 2;
        for (int dy = 0; dy <= 3; dy++)
        {
            int radius = dy <= 1 ? 2 : (dy == 2 ? 1 : 0);
            int y = crownBase + dy;
            for (int dz = -radius; dz <= radius; dz++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (radius == 2 && Math.Abs(dx) == 2 && Math.Abs(dz) == 2) continue;
                    if (dx == 0 && dz == 0 && dy <= 1) continue;
                    SetLocalVoxelIfAir(blockSlabs, lx + dx, y, lz + dz, (byte)leaves);
                }
            }
        }
    }

    private static void StampCherryTree(byte** blockSlabs, int lx, int baseY, int lz, int trunkH)
    {
        for (int dy = 0; dy < trunkH; dy++)
            SetLocalVoxel(blockSlabs, lx, baseY + dy, lz, (byte)VoxelId.CherryLog);

        // Wide billowing pink Sakura blossom canopy with drooping outer petals!
        int crown = baseY + trunkH - 1;
        for (int dy = -1; dy <= 2; dy++)
        {
            int r = dy <= 0 ? 2 : (dy == 1 ? 2 : 1);
            for (int dz = -r; dz <= r; dz++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (r == 2 && Math.Abs(dx) == 2 && Math.Abs(dz) == 2) continue;
                    if (dy == -1 && Math.Abs(dx) < 2 && Math.Abs(dz) < 2) continue; // outer hanging blossom skirt
                    SetLocalVoxelIfAir(blockSlabs, lx + dx, crown + dy, lz + dz, (byte)VoxelId.CherryLeaves);
                }
            }
        }
    }

    private static void StampWillowTree(byte** blockSlabs, int lx, int baseY, int lz, int trunkH)
    {
        for (int dy = 0; dy < trunkH; dy++)
            SetLocalVoxel(blockSlabs, lx, baseY + dy, lz, (byte)VoxelId.OakLog);

        int crown = baseY + trunkH - 1;
        for (int dy = 0; dy <= 2; dy++)
        {
            int r = dy < 2 ? 2 : 1;
            for (int dz = -r; dz <= r; dz++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (r == 2 && Math.Abs(dx) == 2 && Math.Abs(dz) == 2) continue;
                    SetLocalVoxelIfAir(blockSlabs, lx + dx, crown + dy, lz + dz, (byte)VoxelId.WillowLeaves);
                }
            }
        }
        // Hanging willow vine curtains around canopy rim
        for (int s = -2; s <= 2; s += 2)
        {
            for (int hang = 1; hang <= 2; hang++)
            {
                SetLocalVoxelIfAir(blockSlabs, lx + s, crown - hang, lz + 2, (byte)VoxelId.WillowLeaves);
                SetLocalVoxelIfAir(blockSlabs, lx + s, crown - hang, lz - 2, (byte)VoxelId.WillowLeaves);
            }
        }
    }

    private static void StampAcaciaTree(byte** blockSlabs, int lx, int baseY, int lz, int trunkH)
    {
        // Classic Savanna diagonal leaning trunk + wide flat umbrella canopy!
        int cx = lx;
        for (int dy = 0; dy < trunkH; dy++)
        {
            if (dy == trunkH - 2 && cx < 13) cx++;
            SetLocalVoxel(blockSlabs, cx, baseY + dy, lz, (byte)VoxelId.AcaciaLog);
        }
        int topY = baseY + trunkH;
        for (int dz = -2; dz <= 2; dz++)
            for (int dx = -2; dx <= 2; dx++)
                if (!(Math.Abs(dx) == 2 && Math.Abs(dz) == 2))
                    SetLocalVoxelIfAir(blockSlabs, cx + dx, topY, lz + dz, (byte)VoxelId.AcaciaLeaves);
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                SetLocalVoxelIfAir(blockSlabs, cx + dx, topY + 1, lz + dz, (byte)VoxelId.AcaciaLeaves);
    }

    private static void StampPalmTree(byte** blockSlabs, int lx, int baseY, int lz, int trunkH, uint bendDir)
    {
        int cx = lx, cz = lz;
        int bx = bendDir == 0 ? 1 : (bendDir == 1 ? -1 : 0);
        int bz = bendDir == 2 ? 1 : (bendDir == 3 ? -1 : 0);
        for (int dy = 0; dy < trunkH; dy++)
        {
            if (dy == 3 || dy == 5)
            {
                if (cx + bx >= 2 && cx + bx <= 13) cx += bx;
                if (cz + bz >= 2 && cz + bz <= 13) cz += bz;
            }
            SetLocalVoxel(blockSlabs, cx, baseY + dy, cz, (byte)VoxelId.JungleLog);
        }
        int topY = baseY + trunkH;
        SetLocalVoxelIfAir(blockSlabs, cx, topY, cz, (byte)VoxelId.PalmLeaves);
        // 4 arching tropical palm fronds
        for (int d = 1; d <= 2; d++)
        {
            int fy = topY - (d == 2 ? 1 : 0);
            SetLocalVoxelIfAir(blockSlabs, cx + d, fy, cz, (byte)VoxelId.PalmLeaves);
            SetLocalVoxelIfAir(blockSlabs, cx - d, fy, cz, (byte)VoxelId.PalmLeaves);
            SetLocalVoxelIfAir(blockSlabs, cx, fy, cz + d, (byte)VoxelId.PalmLeaves);
            SetLocalVoxelIfAir(blockSlabs, cx, fy, cz - d, (byte)VoxelId.PalmLeaves);
        }
        SetLocalVoxelIfAir(blockSlabs, cx + 1, topY, cz + 1, (byte)VoxelId.PalmLeaves);
        SetLocalVoxelIfAir(blockSlabs, cx - 1, topY, cz - 1, (byte)VoxelId.PalmLeaves);
        SetLocalVoxelIfAir(blockSlabs, cx + 1, topY, cz - 1, (byte)VoxelId.PalmLeaves);
        SetLocalVoxelIfAir(blockSlabs, cx - 1, topY, cz + 1, (byte)VoxelId.PalmLeaves);
    }

    private static void StampGiantMushroom(byte** blockSlabs, int lx, int baseY, int lz, int stemH, bool red)
    {
        for (int dy = 0; dy < stemH; dy++)
            SetLocalVoxel(blockSlabs, lx, baseY + dy, lz, (byte)VoxelId.MushroomStem);

        int capY = baseY + stemH;
        byte capBlock = (byte)(red ? VoxelId.GiantRedMushroomCap : VoxelId.GiantBrownMushroomCap);
        if (red)
        {
            // Classic domed spotted red giant mushroom cap!
            for (int dz = -2; dz <= 2; dz++)
                for (int dx = -2; dx <= 2; dx++)
                    if (Math.Abs(dx) == 2 || Math.Abs(dz) == 2)
                        if (!(Math.Abs(dx) == 2 && Math.Abs(dz) == 2))
                        {
                            SetLocalVoxel(blockSlabs, lx + dx, capY - 2, lz + dz, capBlock);
                            SetLocalVoxel(blockSlabs, lx + dx, capY - 1, lz + dz, capBlock);
                        }
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    SetLocalVoxel(blockSlabs, lx + dx, capY, lz + dz, capBlock);
        }
        else
        {
            // Wide flat umbrella brown giant mushroom cap!
            for (int dz = -2; dz <= 2; dz++)
                for (int dx = -2; dx <= 2; dx++)
                    if (!(Math.Abs(dx) == 2 && Math.Abs(dz) == 2))
                        SetLocalVoxel(blockSlabs, lx + dx, capY, lz + dz, capBlock);
        }
    }

    private static void StampSpire(byte** blockSlabs, int lx, int baseY, int lz, int height, VoxelId baseMat, VoxelId tipMat)
    {
        for (int dy = 0; dy < height; dy++)
        {
            float frac = (float)dy / Math.Max(1, height - 1);
            int r = frac < 0.25f ? 2 : (frac < 0.60f ? 1 : 0);
            byte mat = (byte)(frac >= 0.45f ? tipMat : baseMat);
            for (int dz = -r; dz <= r; dz++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Abs(dx) + Math.Abs(dz) > r) continue;
                    SetLocalVoxel(blockSlabs, lx + dx, baseY + dy, lz + dz, mat);
                }
            }
        }
    }

    private static void StampPine(byte** blockSlabs, int lx, int baseY, int lz, int trunkH)
    {
        for (int dy = 0; dy < trunkH; dy++)
            SetLocalVoxel(blockSlabs, lx, baseY + dy, lz, (byte)VoxelId.OakLog);

        for (int dy = 2; dy <= trunkH + 1; dy++)
        {
            int radius = dy < trunkH - 2 ? 2 : (dy < trunkH ? 1 : 0);
            int y = baseY + dy;
            for (int dz = -radius; dz <= radius; dz++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Abs(dx) + Math.Abs(dz) > radius + 1) continue;
                    if (dx == 0 && dz == 0 && dy < trunkH) continue;
                    SetLocalVoxelIfAir(blockSlabs, lx + dx, y, lz + dz, (byte)VoxelId.OakLeaves);
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetLocalVoxel(byte** blockSlabs, int lx, int wy, int lz, byte block)
    {
        if ((uint)lx >= 16u || (uint)lz >= 16u || (uint)wy >= VoxelCoords.WorldHeight) return;
        byte* slab = blockSlabs[wy >> 4];
        if (slab == null) return;
        slab[((wy & 15) << 8) | (lz << 4) | lx] = block;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetLocalVoxelIfAir(byte** blockSlabs, int lx, int wy, int lz, byte block)
    {
        if ((uint)lx >= 16u || (uint)lz >= 16u || (uint)wy >= VoxelCoords.WorldHeight) return;
        byte* slab = blockSlabs[wy >> 4];
        if (slab == null) return;
        int idx = ((wy & 15) << 8) | (lz << 4) | lx;
        if (slab[idx] == (byte)VoxelId.Air) slab[idx] = block;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsUniformSlab(byte* slab, out byte uniformVal)
    {
        byte first = slab[0];
        ulong pattern = first * 0x0101_0101_0101_0101UL;
        ulong* p64 = (ulong*)slab;
        for (int i = 0; i < VoxelCoords.SubChunkVoxels / 8; i++)
        {
            if (p64[i] != pattern)
            {
                uniformVal = 0;
                return false;
            }
        }
        uniformVal = first;
        return true;
    }
}
