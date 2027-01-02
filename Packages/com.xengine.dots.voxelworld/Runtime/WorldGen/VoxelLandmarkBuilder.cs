using System;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Deterministic MC-style showcase landmark builders (Cozy Oak Village Cabin with Glass windows,
/// Stairs roof, Fence yard, Crafting Table, Lit Furnace, Bookshelf, Chest, Wall Torches, Hanging Lanterns,
/// Campfire, Wildflowers, and a live cascading Waterfall; plus a cross-chunk Torchlit Mineshaft &amp; Lava Cavern).
/// </summary>
public static class VoxelLandmarkBuilder
{
    public readonly record struct VillagePlacement(int OriginX, int BaseY, int OriginZ, Int3 WaterfallTop, Int3 CampfireCell);
    public readonly record struct CavernPlacement(int OriginX, int FloorY, int OriginZ, Int3 LavaPoolCenter);

    /// <summary>
    /// Stamps a complete cozy MC Village Cabin + Courtyard + Campfire + Wildflower Garden +
    /// Stone Cliff Cascading Waterfall onto <paramref name="map"/>.
    /// </summary>
    public static VillagePlacement BuildCozyMcVillageCabin(
        VoxelWorldMap map,
        WaterFlowSystem waterFlow,
        int originX,
        int originZ)
    {
        int rawSurf = map.GetSurfaceHeight(originX, originZ);
        int baseY = Math.Clamp(rawSurf, VoxelCoords.SeaLevel + 2, 74);

        // 1. Level an open sunlit meadow terrace (wider in front -Z so yard & cabin have unobstructed views!)
        for (int dz = -16; dz <= 11; dz++)
        {
            for (int dx = -12; dx <= 13; dx++)
            {
                int wx = originX + dx;
                int wz = originZ + dz;

                // Clear trees/hills above the village clearing
                for (int y = baseY + 1; y <= baseY + 26; y++)
                    map.TrySetVoxel(wx, y, wz, VoxelId.Air);

                // Solid earthen foundation down to existing solid ground
                for (int y = baseY; y >= baseY - 14 && y > 2; y--)
                {
                    if (y == baseY)
                        map.TrySetVoxel(wx, y, wz, VoxelId.Grass);
                    else if (y >= baseY - 2)
                        map.TrySetVoxel(wx, y, wz, VoxelId.Dirt);
                    else if (!map.IsSolid(wx, y, wz))
                        map.TrySetVoxel(wx, y, wz, VoxelId.Stone);
                    else
                        break;
                }
            }
        }

        // 2. Build Cozy Oak Village Cabin: X in [originX - 5 .. originX + 3], Z in [originZ - 1 .. originZ + 5]
        //    Front wall faces -Z (toward Z = originZ - 1) so camera at -Z gets an iconic front-3/4 view!
        int hx0 = originX - 5;
        int hx1 = originX + 3; // width 9
        int hz0 = originZ - 1;
        int hz1 = originZ + 5; // depth 7

        // Cobblestone foundation & oak planks interior floor
        for (int z = hz0; z <= hz1; z++)
        {
            for (int x = hx0; x <= hx1; x++)
            {
                bool edge = x == hx0 || x == hx1 || z == hz0 || z == hz1;
                map.TrySetVoxel(x, baseY, z, edge ? VoxelId.Cobblestone : VoxelId.OakPlanks);
            }
        }

        // Timber walls (4 blocks tall), corner Oak Log pillars, transparent Glass windows, open double front door
        for (int dy = 1; dy <= 4; dy++)
        {
            int y = baseY + dy;
            for (int z = hz0; z <= hz1; z++)
            {
                for (int x = hx0; x <= hx1; x++)
                {
                    bool onX = x == hx0 || x == hx1;
                    bool onZ = z == hz0 || z == hz1;
                    if (!onX && !onZ) continue;

                    // Corner oak beams
                    if (onX && onZ)
                    {
                        map.TrySetVoxel(x, y, z, VoxelId.OakLog);
                        continue;
                    }

                    // Front wall (-Z): classic double Oak Door (left leaf closed, right leaf open!) + 2x2 Glass windows
                    if (z == hz0)
                    {
                        if (x == originX - 1 && dy <= 2)
                        {
                            map.TrySetVoxel(x, y, z, VoxelId.OakDoorClosedNS);
                            continue;
                        }
                        if (x == originX && dy <= 2)
                        {
                            map.TrySetVoxel(x, y, z, VoxelId.OakDoorOpenNS);
                            continue;
                        }
                        if ((x == originX - 1 || x == originX) && dy == 3)
                        {
                            map.TrySetVoxel(x, y, z, VoxelId.OakPlanks);
                            continue;
                        }
                        if ((dy == 2 || dy == 3) && (x == hx0 + 1 || x == hx0 + 2 || x == hx1 - 1))
                        {
                            map.TrySetVoxel(x, y, z, VoxelId.Glass);
                            continue;
                        }
                    }

                    // Side walls: 2x2 Glass windows
                    if ((x == hx0 || x == hx1) && (dy == 2 || dy == 3) && (z >= hz0 + 2 && z <= hz1 - 2))
                    {
                        map.TrySetVoxel(x, y, z, VoxelId.Glass);
                        continue;
                    }

                    // Back wall: Brick fireplace chimney section on left
                    if (z == hz1 && x >= hx0 + 1 && x <= hx0 + 3)
                    {
                        map.TrySetVoxel(x, y, z, VoxelId.Brick);
                        continue;
                    }

                    map.TrySetVoxel(x, y, z, dy == 1 ? VoxelId.Cobblestone : (dy == 4 ? VoxelId.OakLog : VoxelId.OakPlanks));
                }
            }
        }

        // Pitched Gabled Roof (Oak Stairs + Cobblestone Stairs trim + Brick chimney!)
        for (int step = 0; step <= 4; step++)
        {
            int ry = baseY + 5 + step;
            int zFront = hz0 - 1 + step;
            int zBack = hz1 + 1 - step;
            if (zFront > zBack) break;

            for (int x = hx0 - 1; x <= hx1 + 1; x++)
            {
                bool gableTrim = x == hx0 - 1 || x == hx1 + 1;
                VoxelId frontRoof = gableTrim ? VoxelId.CobbleStairs : VoxelId.OakStairsPosZ;
                VoxelId backRoof = gableTrim ? VoxelId.CobbleStairs : VoxelId.OakStairsNegZ;

                if (zFront == zBack)
                {
                    map.TrySetVoxel(x, ry, zFront, gableTrim ? VoxelId.Cobblestone : VoxelId.OakPlanks);
                }
                else
                {
                    map.TrySetVoxel(x, ry, zFront, frontRoof);
                    map.TrySetVoxel(x, ry, zBack, backRoof);
                }

                // Fill gable end triangle walls under roof
                if (x == hx0 || x == hx1)
                {
                    for (int gz = zFront + 1; gz < zBack; gz++)
                        map.TrySetVoxel(x, ry, gz, VoxelId.BirchPlanks);
                }
            }
        }

        // Brick chimney rising through roof
        for (int cy = baseY + 1; cy <= baseY + 10; cy++)
        {
            map.TrySetVoxel(hx0 + 2, cy, hz1, VoxelId.Brick);
            map.TrySetVoxel(hx0 + 2, cy, hz1 + 1, VoxelId.Brick);
        }
        map.TrySetVoxel(hx0 + 2, baseY + 11, hz1, VoxelId.Campfire); // cozy chimney embers!

        // 3. Iconic MC Interior Functional Blocks (visible through front doorway & transparent Glass windows!)
        int inY = baseY + 1;
        map.TrySetVoxel(hx0 + 1, inY, hz1 - 1, VoxelId.CraftingTable);
        map.TrySetVoxel(hx0 + 2, inY, hz1 - 1, VoxelId.FurnaceLit);
        map.TrySetVoxel(hx0 + 3, inY, hz1 - 1, VoxelId.Furnace);
        map.TrySetVoxel(hx1 - 1, inY, hz1 - 1, VoxelId.Bookshelf);
        map.TrySetVoxel(hx1 - 1, inY + 1, hz1 - 1, VoxelId.Bookshelf);
        map.TrySetVoxel(hx1 - 2, inY, hz1 - 1, VoxelId.Bookshelf);
        map.TrySetVoxel(hx1 - 1, inY, hz0 + 2, VoxelId.Chest);
        map.TrySetVoxel(hx0 + 1, inY, hz0 + 2, VoxelId.Chest);

        // Interior & Exterior Warm Lighting: Hanging Iron Lanterns + Angled Wall Torches!
        map.TrySetVoxel(originX - 1, baseY + 4, originZ + 2, VoxelId.Lantern);
        map.TrySetVoxel(hx0 + 1, baseY + 3, hz0 + 1, VoxelId.TorchWallPosX);
        map.TrySetVoxel(hx1 - 1, baseY + 3, hz0 + 1, VoxelId.TorchWallNegX);

        // Front porch flanking Wall Torches & Lantern overhang
        map.TrySetVoxel(originX - 2, baseY + 3, hz0 - 1, VoxelId.TorchWallNegZ);
        map.TrySetVoxel(originX + 1, baseY + 3, hz0 - 1, VoxelId.TorchWallNegZ);
        map.TrySetVoxel(originX - 1, baseY + 4, hz0 - 1, VoxelId.Lantern);

        // Cobblestone & Gravel stepping path leading out from the front Oak Door threshold
        for (int dz = 1; dz <= 6; dz++)
        {
            map.TrySetVoxel(originX - 1, baseY, hz0 - dz, (dz & 1) == 0 ? VoxelId.Cobblestone : VoxelId.Gravel);
            map.TrySetVoxel(originX, baseY, hz0 - dz, (dz & 1) == 1 ? VoxelId.Cobblestone : VoxelId.Gravel);
        }

        // 4. Front Yard Auto-Connecting Oak Fence Perimeter + Blazing Campfire + Benches
        int yardZ = hz0 - 6;
        for (int x = hx0 - 2; x <= hx1 + 1; x++)
        {
            if (x == originX - 1 || x == originX) continue; // open front garden gate!
            map.TrySetVoxel(x, baseY + 1, yardZ, VoxelId.OakFence);
        }
        for (int z = yardZ; z <= hz0 + 1; z++)
            map.TrySetVoxel(hx0 - 2, baseY + 1, z, VoxelId.OakFence);

        // Gate post Iron Lanterns & yard Floor Torches
        map.TrySetVoxel(originX - 2, baseY + 2, yardZ, VoxelId.Lantern);
        map.TrySetVoxel(originX + 1, baseY + 2, yardZ, VoxelId.Lantern);
        map.TrySetVoxel(hx0 - 2, baseY + 2, yardZ, VoxelId.Torch);

        // Cozy Campfire & Oak Slab log benches in front-left courtyard
        Int3 campfireCell = new(originX - 4, baseY + 1, hz0 - 3);
        map.TrySetVoxel(campfireCell.X, baseY, campfireCell.Z, VoxelId.Cobblestone);
        map.TrySetVoxel(campfireCell.X, campfireCell.Y, campfireCell.Z, VoxelId.Campfire);
        map.TrySetVoxel(campfireCell.X - 2, baseY + 1, campfireCell.Z, VoxelId.OakSlab);
        map.TrySetVoxel(campfireCell.X, baseY + 1, campfireCell.Z - 2, VoxelId.OakSlab);

        // 5. Lush MC Alpha-Cutout Wildflowers & Grass around the cabin yard
        (int fx, int fz, VoxelId flower)[] garden =
        [
            (hx0 - 1, hz0 - 1, VoxelId.Poppy),
            (hx0, hz0 - 2, VoxelId.Dandelion),
            (hx0 + 1, hz0 - 2, VoxelId.TallGrass),
            (hx0 - 1, hz0 - 4, VoxelId.BlueOrchid),
            (hx0 + 2, hz0 - 4, VoxelId.Poppy),
            (originX + 2, hz0 - 2, VoxelId.Dandelion),
            (originX + 3, hz0 - 3, VoxelId.Poppy),
            (originX + 2, hz0 - 5, VoxelId.BlueOrchid),
            (originX + 4, hz0 - 4, VoxelId.TallGrass),
            (originX - 6, hz0 - 2, VoxelId.TallGrass),
            (originX - 6, hz0 - 3, VoxelId.RedMushroom),
            (originX - 7, hz0 - 1, VoxelId.Poppy),
            (originX - 7, hz0 - 4, VoxelId.Dandelion),
            (originX - 3, hz0 - 7, VoxelId.TallGrass),
            (originX + 2, hz0 - 7, VoxelId.Poppy),
            (originX + 3, hz0 - 7, VoxelId.BlueOrchid),
            (originX - 5, hz0 - 7, VoxelId.Dandelion),
        ];
        foreach (var (fx, fz, fl) in garden)
        {
            if (map.GetVoxel(fx, baseY + 1, fz) == (byte)VoxelId.Air && map.IsSolid(fx, baseY, fz))
                map.TrySetVoxel(fx, baseY + 1, fz, fl);
        }

        // 6. Scenic Stone Waterfall Cliff & Crystal Pond right beside the cabin (+X side!)
        int cliffX = originX + 7;
        int cliffZ = originZ + 1;
        for (int dz = -2; dz <= 3; dz++)
        {
            for (int dx = 0; dx <= 4; dx++)
            {
                int h = (dx == 0 ? 5 : 7) - Math.Abs(dz) / 2;
                for (int y = baseY; y <= baseY + h; y++)
                {
                    VoxelId b = (y == baseY + h) ? VoxelId.Grass : (dx == 0 && y > baseY + 2 ? VoxelId.Cobblestone : VoxelId.Stone);
                    map.TrySetVoxel(cliffX + dx, y, cliffZ + dz, b);
                }
            }
        }

        // Carve clear sand-lined pond basin in front-right of the cliff (depth 2)
        for (int dz = -5; dz <= 1; dz++)
        {
            for (int dx = 4; dx <= 8; dx++)
            {
                int wx = originX + dx;
                int wz = originZ + dz;
                if (dx >= 7 && dz >= -1) continue; // cliff rock base
                map.TrySetVoxel(wx, baseY - 2, wz, VoxelId.Sand);
                map.TrySetVoxel(wx, baseY - 1, wz, VoxelId.Water);
                map.TrySetVoxel(wx, baseY, wz, VoxelId.Water);
                map.TrySetVoxel(wx, baseY + 1, wz, VoxelId.Air);
            }
        }

        // Plant riverside Sugar Cane (2 blocks tall) + pond-side Lantern!
        int caneX = originX + 3;
        int caneZ = originZ - 3;
        map.TrySetVoxel(caneX, baseY, caneZ, VoxelId.Sand);
        map.TrySetVoxel(caneX, baseY + 1, caneZ, VoxelId.SugarCane);
        map.TrySetVoxel(caneX, baseY + 2, caneZ, VoxelId.SugarCane);
        map.TrySetVoxel(originX + 9, baseY, originZ - 3, VoxelId.Sand);
        map.TrySetVoxel(originX + 9, baseY + 1, originZ - 3, VoxelId.SugarCane);
        map.TrySetVoxel(originX + 9, baseY + 2, originZ - 3, VoxelId.SugarCane);

        map.TrySetVoxel(originX + 4, baseY + 1, originZ - 5, VoxelId.OakFence);
        map.TrySetVoxel(originX + 4, baseY + 2, originZ - 5, VoxelId.Lantern);

        // Place Water Source at cliff crest & flow live down the face into the pond!
        Int3 waterTop = new(cliffX + 1, baseY + 7, cliffZ - 1);
        map.TrySetVoxel(waterTop.X, waterTop.Y, waterTop.Z, VoxelId.Water);
        map.TrySetVoxel(cliffX, baseY + 6, cliffZ - 1, VoxelId.Air);
        map.TrySetVoxel(cliffX, baseY + 7, cliffZ - 1, VoxelId.Air);
        map.TrySetVoxel(cliffX - 1, baseY + 6, cliffZ - 1, VoxelId.Air);
        // Guide waterfall channel off front lip of cliff cleanly into pond
        map.TrySetVoxel(cliffX, baseY + 5, cliffZ - 1, VoxelId.Stone);
        map.TrySetVoxel(cliffX + 1, baseY + 6, cliffZ - 1, VoxelId.Stone);
        map.TrySetVoxel(cliffX + 2, baseY + 7, cliffZ - 1, VoxelId.Stone);
        map.TrySetVoxel(cliffX + 1, baseY + 7, cliffZ, VoxelId.Stone);
        map.TrySetVoxel(cliffX + 1, baseY + 7, cliffZ - 2, VoxelId.Stone);

        waterFlow.EnqueueNeighborhood(waterTop);
        waterFlow.StepImmediate(640);

        // Mark wide lighting radius dirty so smooth cross-chunk torch/lantern/campfire light bakes cleanly
        int ccx = VoxelCoords.FloorDiv16(originX);
        int ccz = VoxelCoords.FloorDiv16(originZ);
        map.MarkLightingDirtyRadius(ccx, ccz, radius: 2);

        return new VillagePlacement(originX, baseY, originZ, waterTop, campfireCell);
    }

    /// <summary>
    /// Carves a dramatic subterranean Mineshaft &amp; Glowing Lava Cavern straddling a chunk border
    /// (<paramref name="originX"/> = 16) with Timber Arch supports, angled Wall Torches, Hanging Lanterns,
    /// Diamond/Gold/Emerald/Redstone Ore veins, a miner's Crafting/Furnace camp, and a recessed Lava pool.
    /// </summary>
    public static CavernPlacement BuildTorchlitMineshaftCavern(
        VoxelWorldMap map,
        WaterFlowSystem waterFlow,
        int originX = 16,
        int floorY = 24,
        int originZ = 16)
    {
        // Carve enclosed arched underground cavern: X in [originX-6..originX+6] (crosses x=15|16 chunk seam!),
        // Z in [originZ-4..originZ+14], Y in [floorY..floorY+7]
        for (int dz = -5; dz <= 15; dz++)
        {
            for (int dx = -7; dx <= 7; dx++)
            {
                for (int dy = -2; dy <= 9; dy++)
                {
                    int wx = originX + dx;
                    int wy = floorY + dy;
                    int wz = originZ + dz;

                    // Natural elliptical tunnel cross-section
                    float nx = dx / 6.0f;
                    float ny = (dy - 2.6f) / 4.2f;
                    bool inside = (nx * nx + ny * ny < 1.0f) && dy >= 1 && dz >= -3 && dz <= 13;

                    if (inside)
                    {
                        map.TrySetVoxel(wx, wy, wz, VoxelId.Air);
                    }
                    else if (dy <= 0)
                    {
                        map.TrySetVoxel(wx, wy, wz, dy == 0 && ((wx + wz) & 3) == 0 ? VoxelId.Cobblestone : VoxelId.DeepSlate);
                    }
                    else
                    {
                        // Solid cave shell so zero daylight leaks in — 100% pure MC blocklight showcase!
                        VoxelId wallBlock = wy <= floorY + 2 ? VoxelId.DeepSlate : VoxelId.Stone;
                        map.TrySetVoxel(wx, wy, wz, wallBlock);
                    }
                }
            }
        }

        // Embed rich sparkling Mineral Ore Veins along both cavern walls!
        (int dx, int dy, int dz, VoxelId ore)[] oreVeins =
        [
            (-5, 2, 3, VoxelId.DiamondOre), (-5, 3, 4, VoxelId.DiamondOre), (-5, 2, 4, VoxelId.DiamondOre),
            ( 5, 2, 5, VoxelId.EmeraldOre), ( 5, 3, 5, VoxelId.EmeraldOre), ( 5, 2, 6, VoxelId.EmeraldOre),
            (-5, 3, 8, VoxelId.GoldOre),    (-5, 2, 9, VoxelId.GoldOre),    (-4, 4, 8, VoxelId.GoldOre),
            ( 5, 2, 9, VoxelId.RedstoneOre),( 5, 3, 9, VoxelId.RedstoneOre),( 5, 2, 10, VoxelId.RedstoneOre),
            (-5, 4, 1, VoxelId.IronOre),    (-5, 3, 2, VoxelId.IronOre),
            ( 5, 4, 2, VoxelId.CoalOre),    ( 5, 3, 3, VoxelId.CoalOre),
            ( 0, 2, 14, VoxelId.DiamondOre),( 1, 3, 14, VoxelId.DiamondOre),(-1, 2, 14, VoxelId.GoldOre),
        ];
        foreach (var (dx, dy, dz, ore) in oreVeins)
            map.TrySetVoxel(originX + dx, floorY + dy, originZ + dz, ore);

        // Classic MC Mineshaft Oak Timber Arches + Angled Wall Torches + Hanging Iron Lanterns!
        int[] archZs = [originZ + 1, originZ + 6, originZ + 11];
        for (int a = 0; a < archZs.Length; a++)
        {
            int az = archZs[a];
            for (int dy = 1; dy <= 5; dy++)
            {
                map.TrySetVoxel(originX - 3, floorY + dy, az, VoxelId.OakLog);
                map.TrySetVoxel(originX + 3, floorY + dy, az, VoxelId.OakLog);
            }
            for (int dx = -3; dx <= 3; dx++)
                map.TrySetVoxel(originX + dx, floorY + 5, az, VoxelId.OakPlanks);

            // Fence braces
            map.TrySetVoxel(originX - 3, floorY + 1, az - 1, VoxelId.OakFence);
            map.TrySetVoxel(originX + 3, floorY + 1, az - 1, VoxelId.OakFence);

            // Angled Wall Torches mounted directly on the Oak Log posts facing inward across x=15|16!
            map.TrySetVoxel(originX - 2, floorY + 3, az, VoxelId.TorchWallPosX);
            map.TrySetVoxel(originX + 2, floorY + 3, az, VoxelId.TorchWallNegX);

            // Hanging Iron Lantern from center crossbeam
            map.TrySetVoxel(originX, floorY + 4, az, VoxelId.Lantern);
        }

        // Miner's Camp on the left alcove: Crafting Table, Lit Furnace, Chest, Red Mushrooms
        map.TrySetVoxel(originX - 4, floorY + 1, originZ + 3, VoxelId.CraftingTable);
        map.TrySetVoxel(originX - 4, floorY + 1, originZ + 4, VoxelId.FurnaceLit);
        map.TrySetVoxel(originX - 4, floorY + 1, originZ + 5, VoxelId.Chest);
        map.TrySetVoxel(originX - 2, floorY + 1, originZ + 2, VoxelId.RedMushroom);
        map.TrySetVoxel(originX + 3, floorY + 1, originZ + 4, VoxelId.RedMushroom);

        // Recessed Glowing Molten Lava Pool at far right/center (emits vibrant warm orange glow!)
        Int3 lavaCenter = new(originX + 1, floorY, originZ + 10);
        for (int dz = 8; dz <= 12; dz++)
        {
            for (int dx = -1; dx <= 3; dx++)
            {
                map.TrySetVoxel(originX + dx, floorY - 1, originZ + dz, VoxelId.DeepSlate);
                map.TrySetVoxel(originX + dx, floorY, originZ + dz, VoxelId.Lava);
            }
        }
        // Cobblestone bridge walkway across front of lava pool + glowing lava fall on back rock!
        for (int dx = -2; dx <= 3; dx++)
            map.TrySetVoxel(originX + dx, floorY, originZ + 7, VoxelId.Cobblestone);

        Int3 lavaSpout = new(originX + 2, floorY + 3, originZ + 12);
        map.TrySetVoxel(lavaSpout.X, lavaSpout.Y, lavaSpout.Z, VoxelId.Lava);
        waterFlow.EnqueueNeighborhood(lavaSpout);
        waterFlow.StepImmediate(200);

        int ccx = VoxelCoords.FloorDiv16(originX);
        int ccz = VoxelCoords.FloorDiv16(originZ);
        map.MarkLightingDirtyRadius(ccx, ccz, radius: 2);

        return new CavernPlacement(originX, floorY, originZ, lavaCenter);
    }

    /// <summary>
    /// Stamps a monumental Golden Sandstone Desert Temple &amp; Brazier Obelisks for the Glider Flight Corridor.
    /// </summary>
    public static Int3 BuildDesertSandstoneTemple(VoxelWorldMap map, int originX, int originZ)
    {
        int baseY = Math.Clamp(map.GetSurfaceHeight(originX, originZ), VoxelCoords.SeaLevel + 2, 70);

        for (int dz = -11; dz <= 11; dz++)
        {
            for (int dx = -11; dx <= 11; dx++)
            {
                int wx = originX + dx, wz = originZ + dz;
                for (int y = baseY + 1; y <= baseY + 20; y++) map.TrySetVoxel(wx, y, wz, VoxelId.Air);
                for (int y = baseY; y >= baseY - 10 && y > 2; y--)
                {
                    if (y == baseY) map.TrySetVoxel(wx, y, wz, VoxelId.Sand);
                    else if (!map.IsSolid(wx, y, wz)) map.TrySetVoxel(wx, y, wz, VoxelId.Sandstone);
                    else break;
                }
            }
        }

        // Stepped Sandstone Pyramid (13x13 base rising 7 tiers with golden beacon apex)
        for (int step = 0; step <= 6; step++)
        {
            int r = 6 - step;
            int y = baseY + 1 + step;
            for (int dz = -r; dz <= r; dz++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    bool edge = Math.Abs(dx) == r || Math.Abs(dz) == r;
                    if (edge || step == 6)
                        map.TrySetVoxel(originX + dx, y, originZ + dz,
                            (step == 3 && edge && ((dx + dz) & 1) == 0) ? VoxelId.TerracottaBand : VoxelId.Sandstone);
                }
            }
        }
        map.TrySetVoxel(originX, baseY + 8, originZ, VoxelId.Glowstone);
        map.TrySetVoxel(originX, baseY + 9, originZ, VoxelId.Campfire);

        // 4 Corner Obelisk Towers with Wall Torches & Blazing Braziers!
        int[] signs = [-8, 8];
        foreach (int sx in signs)
        {
            foreach (int sz in signs)
            {
                int tx = originX + sx, tz = originZ + sz;
                for (int dy = 1; dy <= 9; dy++)
                    map.TrySetVoxel(tx, baseY + dy, tz, dy == 6 ? VoxelId.GoldOre : VoxelId.Sandstone);
                map.TrySetVoxel(tx, baseY + 10, tz, VoxelId.Campfire);
                map.TrySetVoxel(tx + 1, baseY + 8, tz, VoxelId.TorchWallPosX);
                map.TrySetVoxel(tx - 1, baseY + 8, tz, VoxelId.TorchWallNegX);
                map.TrySetVoxel(tx, baseY + 8, tz + 1, VoxelId.TorchWallPosZ);
                map.TrySetVoxel(tx, baseY + 8, tz - 1, VoxelId.TorchWallNegZ);
            }
        }

        map.MarkLightingDirtyRadius(VoxelCoords.FloorDiv16(originX), VoxelCoords.FloorDiv16(originZ), radius: 2);
        return new Int3(originX, baseY, originZ);
    }

    /// <summary>
    /// Stamps an Arctic Snow-Capped Watchtower &amp; Warm Lantern Camp in the Snow Tundra biome.
    /// </summary>
    public static Int3 BuildArcticSnowWatchtower(VoxelWorldMap map, int originX, int originZ)
    {
        int baseY = Math.Clamp(map.GetSurfaceHeight(originX, originZ), VoxelCoords.SeaLevel + 2, 74);

        for (int dz = -9; dz <= 9; dz++)
        {
            for (int dx = -9; dx <= 9; dx++)
            {
                int wx = originX + dx, wz = originZ + dz;
                for (int y = baseY + 1; y <= baseY + 22; y++) map.TrySetVoxel(wx, y, wz, VoxelId.Air);
                for (int y = baseY; y >= baseY - 10 && y > 2; y--)
                {
                    if (y == baseY) map.TrySetVoxel(wx, y, wz, VoxelId.Snow);
                    else if (!map.IsSolid(wx, y, wz)) map.TrySetVoxel(wx, y, wz, VoxelId.Stone);
                    else break;
                }
            }
        }

        // Cobblestone & Oak Log Lighthouse Watchtower (5x5 footprint, 11 blocks tall)
        for (int dy = 1; dy <= 11; dy++)
        {
            int y = baseY + dy;
            for (int dz = -2; dz <= 2; dz++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    bool edge = Math.Abs(dx) == 2 || Math.Abs(dz) == 2;
                    if (!edge && dy != 11) continue;
                    bool corner = Math.Abs(dx) == 2 && Math.Abs(dz) == 2;
                    if (dy >= 9 && dy <= 10 && !corner)
                    {
                        map.TrySetVoxel(originX + dx, y, originZ + dz, VoxelId.Glass);
                    }
                    else
                    {
                        map.TrySetVoxel(originX + dx, y, originZ + dz,
                            corner ? VoxelId.OakLog : (dy == 11 ? VoxelId.Snow : VoxelId.Cobblestone));
                    }
                }
            }
        }
        // Blazing Beacon Core inside the glass lantern room + 4 corner campfires!
        map.TrySetVoxel(originX, baseY + 9, originZ, VoxelId.Glowstone);
        map.TrySetVoxel(originX, baseY + 10, originZ, VoxelId.Glowstone);
        map.TrySetVoxel(originX, baseY + 12, originZ, VoxelId.Campfire);

        // Ring of 4 Warm Lantern Posts + Snow Campfires around base
        int[] offsets = [-6, 6];
        foreach (int ox in offsets)
        {
            foreach (int oz in offsets)
            {
                int px = originX + ox, pz = originZ + oz;
                map.TrySetVoxel(px, baseY + 1, pz, VoxelId.Cobblestone);
                map.TrySetVoxel(px, baseY + 2, pz, VoxelId.OakFence);
                map.TrySetVoxel(px, baseY + 3, pz, VoxelId.OakFence);
                map.TrySetVoxel(px, baseY + 4, pz, VoxelId.Lantern);
            }
        }
        map.TrySetVoxel(originX - 5, baseY + 1, originZ, VoxelId.Campfire);
        map.TrySetVoxel(originX + 5, baseY + 1, originZ, VoxelId.Campfire);
        map.TrySetVoxel(originX, baseY + 1, originZ - 5, VoxelId.Campfire);

        map.MarkLightingDirtyRadius(VoxelCoords.FloorDiv16(originX), VoxelCoords.FloorDiv16(originZ), radius: 2);
        return new Int3(originX, baseY, originZ);
    }

    /// <summary>
    /// Stamps a dramatic Gothic Dark-Dungeon Fortress Keep with glowing Molten Lava Moat,
    /// Crenellated Corner Towers, Hanging Iron Lantern Bridge, Wall Torches, and Central Lava Citadel!
    /// </summary>
    public static Int3 BuildDungeonFortressKeep(VoxelWorldMap map, WaterFlowSystem waterFlow, int originX, int originZ)
    {
        int baseY = Math.Clamp(map.GetSurfaceHeight(originX, originZ), VoxelCoords.SeaLevel + 3, 66);

        // 1. Level Gothic Courtyard + Carve Glowing Molten Lava Moat around Keep!
        for (int dz = -14; dz <= 14; dz++)
        {
            for (int dx = -14; dx <= 14; dx++)
            {
                int wx = originX + dx, wz = originZ + dz;
                int cheb = Math.Max(Math.Abs(dx), Math.Abs(dz));
                for (int y = baseY + 1; y <= baseY + 26; y++) map.TrySetVoxel(wx, y, wz, VoxelId.Air);

                if (cheb >= 11 && cheb <= 13 && Math.Abs(dx) > 2 && Math.Abs(dz) > 2)
                {
                    // Sunken glowing lava moat!
                    map.TrySetVoxel(wx, baseY - 2, wz, VoxelId.DeepSlate);
                    map.TrySetVoxel(wx, baseY - 1, wz, VoxelId.Lava);
                    map.TrySetVoxel(wx, baseY, wz, VoxelId.Lava);
                }
                else
                {
                    for (int y = baseY; y >= baseY - 12 && y > 2; y--)
                    {
                        if (y == baseY)
                            map.TrySetVoxel(wx, y, wz, ((wx + wz) & 3) == 0 ? VoxelId.Brick : VoxelId.DeepSlate);
                        else if (!map.IsSolid(wx, y, wz))
                            map.TrySetVoxel(wx, y, wz, VoxelId.DeepSlate);
                        else
                            break;
                    }
                }
            }
        }

        // 2. Fortress Curtain Walls (19x19, 7 blocks tall with battlements & open North/South arch gates!)
        for (int dy = 1; dy <= 7; dy++)
        {
            int y = baseY + dy;
            for (int dz = -9; dz <= 9; dz++)
            {
                for (int dx = -9; dx <= 9; dx++)
                {
                    bool onWall = Math.Abs(dx) == 9 || Math.Abs(dz) == 9;
                    if (!onWall) continue;
                    // Grand open gate arches on -Z and +Z sides
                    if (Math.Abs(dz) == 9 && Math.Abs(dx) <= 2 && dy <= 5) continue;
                    // Crenellations along top rim
                    if (dy == 7 && ((dx + dz) & 1) != 0) continue;

                    VoxelId wallBlk = (dy == 1 || dy == 6) ? VoxelId.DeepSlate
                        : (dy == 4 ? VoxelId.Brick : VoxelId.Cobblestone);
                    map.TrySetVoxel(originX + dx, y, originZ + dz, wallBlk);
                }
            }
        }

        // 3. Four Towering Gothic Corner Bastions (13 blocks tall with blazing brazier crowns & wall torches!)
        int[] corners = [-9, 9];
        foreach (int cx in corners)
        {
            foreach (int cz in corners)
            {
                for (int dy = 1; dy <= 13; dy++)
                {
                    for (int tz = -1; tz <= 1; tz++)
                    {
                        for (int tx = -1; tx <= 1; tx++)
                        {
                            bool edge = Math.Abs(tx) == 1 || Math.Abs(tz) == 1;
                            if (!edge && dy < 12) continue;
                            if (dy == 13 && (tx == 0 || tz == 0)) continue; // corner merlons
                            VoxelId tb = (dy == 10 && (tx == 0 || tz == 0)) ? VoxelId.RedstoneOre
                                : ((dy & 1) == 0 ? VoxelId.Brick : VoxelId.DeepSlate);
                            map.TrySetVoxel(originX + cx + tx, baseY + dy, originZ + cz + tz, tb);
                        }
                    }
                }
                map.TrySetVoxel(originX + cx, baseY + 13, originZ + cz, VoxelId.Campfire);
                map.TrySetVoxel(originX + cx, baseY + 12, originZ + cz, VoxelId.Glowstone);
            }
        }

        // 4. Central Dungeon Spire with Cascading Lava Fountain + Hanging Iron Lantern Colonnade!
        for (int dy = 1; dy <= 15; dy++)
        {
            for (int dz = -2; dz <= 2; dz++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    bool edge = Math.Abs(dx) == 2 || Math.Abs(dz) == 2;
                    if (!edge && dy != 14) continue;
                    bool corner = Math.Abs(dx) == 2 && Math.Abs(dz) == 2;
                    if (!corner && dy >= 2 && dy <= 11) continue; // open gothic arches on all 4 sides!
                    map.TrySetVoxel(originX + dx, baseY + dy, originZ + dz, corner ? VoxelId.DeepSlate : VoxelId.Brick);
                }
            }
        }
        map.TrySetVoxel(originX, baseY + 15, originZ, VoxelId.Glowstone);
        map.TrySetVoxel(originX, baseY + 16, originZ, VoxelId.Campfire);
        // Hanging iron lanterns along central walkway & gates
        for (int z = -12; z <= 12; z += 4)
        {
            map.TrySetVoxel(originX - 3, baseY + 1, originZ + z, VoxelId.Cobblestone);
            map.TrySetVoxel(originX - 3, baseY + 2, originZ + z, VoxelId.OakFence);
            map.TrySetVoxel(originX - 3, baseY + 3, originZ + z, VoxelId.OakFence);
            map.TrySetVoxel(originX - 3, baseY + 4, originZ + z, VoxelId.Lantern);

            map.TrySetVoxel(originX + 3, baseY + 1, originZ + z, VoxelId.Cobblestone);
            map.TrySetVoxel(originX + 3, baseY + 2, originZ + z, VoxelId.OakFence);
            map.TrySetVoxel(originX + 3, baseY + 3, originZ + z, VoxelId.OakFence);
            map.TrySetVoxel(originX + 3, baseY + 4, originZ + z, VoxelId.Lantern);
        }

        // Recessed Lava Core under central spire arches!
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                map.TrySetVoxel(originX + dx, baseY, originZ + dz, VoxelId.Lava);

        Int3 lavaSpout = new(originX, baseY + 12, originZ);
        map.TrySetVoxel(lavaSpout.X, lavaSpout.Y, lavaSpout.Z, VoxelId.Lava);
        waterFlow.EnqueueNeighborhood(lavaSpout);
        waterFlow.StepImmediate(200);

        map.MarkLightingDirtyRadius(VoxelCoords.FloorDiv16(originX), VoxelCoords.FloorDiv16(originZ), radius: 2);
        return new Int3(originX, baseY, originZ);
    }

    /// <summary>Stamps a crimson-and-oak Cherry Blossom Torii Gate &amp; Sakura Lantern Pavilion in CherryGrove.</summary>
    public static Int3 BuildCherrySakuraShrine(VoxelWorldMap map, int originX, int originZ)
    {
        int baseY = Math.Clamp(map.GetSurfaceHeight(originX, originZ), VoxelCoords.SeaLevel + 2, 72);
        for (int dz = -8; dz <= 8; dz++)
        {
            for (int dx = -8; dx <= 8; dx++)
            {
                int wx = originX + dx, wz = originZ + dz;
                for (int y = baseY + 1; y <= baseY + 16; y++) map.TrySetVoxel(wx, y, wz, VoxelId.Air);
                for (int y = baseY; y >= baseY - 8 && y > 2; y--)
                {
                    if (y == baseY) map.TrySetVoxel(wx, y, wz, Math.Abs(dx) <= 1 ? VoxelId.Cobblestone : VoxelId.CherryPetalGrass);
                    else if (!map.IsSolid(wx, y, wz)) map.TrySetVoxel(wx, y, wz, VoxelId.Dirt);
                    else break;
                }
            }
        }

        // Grand Crimson Torii Gate (-Z entrance)
        for (int dy = 1; dy <= 7; dy++)
        {
            map.TrySetVoxel(originX - 4, baseY + dy, originZ - 5, VoxelId.Brick);
            map.TrySetVoxel(originX + 4, baseY + dy, originZ - 5, VoxelId.Brick);
        }
        for (int dx = -6; dx <= 6; dx++)
        {
            map.TrySetVoxel(originX + dx, baseY + 7, originZ - 5, VoxelId.Brick);
            map.TrySetVoxel(originX + dx, baseY + 8, originZ - 5, Math.Abs(dx) >= 5 ? VoxelId.CherryLog : VoxelId.Brick);
            if (Math.Abs(dx) <= 4) map.TrySetVoxel(originX + dx, baseY + 5, originZ - 5, VoxelId.OakPlanks);
        }
        map.TrySetVoxel(originX, baseY + 4, originZ - 5, VoxelId.Lantern);

        // Elevated Sakura Wooden Pavilion with Pink Blossom Corner Trees
        for (int dz = -1; dz <= 5; dz++)
            for (int dx = -4; dx <= 4; dx++)
                map.TrySetVoxel(originX + dx, baseY + 1, originZ + dz, VoxelId.OakPlanks);
        foreach (int px in new[] { -4, 4 })
            foreach (int pz in new[] { -1, 5 })
                for (int dy = 2; dy <= 6; dy++)
                    map.TrySetVoxel(originX + px, baseY + dy, originZ + pz, VoxelId.CherryLog);
        for (int dz = -2; dz <= 6; dz++)
            for (int dx = -5; dx <= 5; dx++)
                map.TrySetVoxel(originX + dx, baseY + 7, originZ + dz, (Math.Abs(dx) == 5 || dz == -2 || dz == 6) ? VoxelId.Brick : VoxelId.OakStairs);
        map.TrySetVoxel(originX, baseY + 6, originZ + 2, VoxelId.Lantern);
        map.TrySetVoxel(originX - 2, baseY + 6, originZ + 2, VoxelId.Lantern);
        map.TrySetVoxel(originX + 2, baseY + 6, originZ + 2, VoxelId.Lantern);

        map.MarkLightingDirtyRadius(VoxelCoords.FloorDiv16(originX), VoxelCoords.FloorDiv16(originZ), radius: 2);
        return new Int3(originX, baseY, originZ);
    }

    /// <summary>Stamps a radiant Amethyst &amp; Cyan Crystal Spire Sanctuary in CrystalHighlands.</summary>
    public static Int3 BuildCrystalSpireSanctuary(VoxelWorldMap map, int originX, int originZ)
    {
        int baseY = Math.Clamp(map.GetSurfaceHeight(originX, originZ), VoxelCoords.SeaLevel + 2, 72);
        for (int dz = -9; dz <= 9; dz++)
        {
            for (int dx = -9; dx <= 9; dx++)
            {
                int wx = originX + dx, wz = originZ + dz;
                if (dx * dx + dz * dz > 85) continue;
                for (int y = baseY + 1; y <= baseY + 20; y++) map.TrySetVoxel(wx, y, wz, VoxelId.Air);
                for (int y = baseY; y >= baseY - 8 && y > 2; y--)
                {
                    if (y == baseY) map.TrySetVoxel(wx, y, wz, ((dx * dx + dz * dz) < 20) ? VoxelId.AmethystBlock : VoxelId.Basalt);
                    else if (!map.IsSolid(wx, y, wz)) map.TrySetVoxel(wx, y, wz, VoxelId.Basalt);
                    else break;
                }
            }
        }

        // Central towering glowing Cyan-and-Amethyst Crystal Obelisk (16 blocks tall!)
        for (int dy = 1; dy <= 16; dy++)
        {
            int r = dy < 4 ? 2 : (dy < 10 ? 1 : 0);
            VoxelId mat = dy >= 7 ? VoxelId.CyanCrystal : (dy >= 4 ? VoxelId.AmethystCrystal : VoxelId.AmethystBlock);
            for (int dz = -r; dz <= r; dz++)
                for (int dx = -r; dx <= r; dx++)
                    if (Math.Abs(dx) + Math.Abs(dz) <= r)
                        map.TrySetVoxel(originX + dx, baseY + dy, originZ + dz, mat);
        }

        // 6 Encircling Faceted Crystal Spires
        (int ox, int oz, bool cyan)[] ring = [(-6, 0, false), (6, 0, false), (-4, -5, true), (4, -5, true), (-4, 5, true), (4, 5, true)];
        foreach (var (ox, oz, cyan) in ring)
        {
            for (int dy = 1; dy <= 10; dy++)
            {
                VoxelId mat = dy >= 5 ? (cyan ? VoxelId.CyanCrystal : VoxelId.AmethystCrystal) : VoxelId.AmethystBlock;
                map.TrySetVoxel(originX + ox, baseY + dy, originZ + oz, mat);
                if (dy <= 5)
                {
                    map.TrySetVoxel(originX + ox + 1, baseY + dy, originZ + oz, VoxelId.AmethystBlock);
                    map.TrySetVoxel(originX + ox, baseY + dy, originZ + oz + 1, VoxelId.AmethystBlock);
                }
            }
        }

        map.MarkLightingDirtyRadius(VoxelCoords.FloorDiv16(originX), VoxelCoords.FloorDiv16(originZ), radius: 2);
        return new Int3(originX, baseY, originZ);
    }

    /// <summary>Stamps an overgrown Mossy Stone Brick Ruined Temple &amp; Aqueduct in AncientMossyRuins.</summary>
    public static Int3 BuildAncientMossyTemple(VoxelWorldMap map, int originX, int originZ)
    {
        int baseY = Math.Clamp(map.GetSurfaceHeight(originX, originZ), VoxelCoords.SeaLevel + 2, 72);
        for (int dz = -10; dz <= 10; dz++)
        {
            for (int dx = -10; dx <= 10; dx++)
            {
                int wx = originX + dx, wz = originZ + dz;
                for (int y = baseY + 1; y <= baseY + 18; y++) map.TrySetVoxel(wx, y, wz, VoxelId.Air);
                for (int y = baseY; y >= baseY - 10 && y > 2; y--)
                {
                    if (y == baseY) map.TrySetVoxel(wx, y, wz, ((wx + wz) & 1) == 0 ? VoxelId.MossyStoneBrick : VoxelId.MossBlock);
                    else if (!map.IsSolid(wx, y, wz)) map.TrySetVoxel(wx, y, wz, VoxelId.Cobblestone);
                    else break;
                }
            }
        }

        // Weathered Mossy Colonnade & Stepped Emerald-Lit Altar
        for (int z = -7; z <= 7; z += 7)
        {
            for (int x = -7; x <= 7; x += 7)
            {
                if (x == 0 && z == 0) continue;
                int colH = (Math.Abs(x) == 7 && Math.Abs(z) == 7) ? 9 : 7;
                for (int dy = 1; dy <= colH; dy++)
                    map.TrySetVoxel(originX + x, baseY + dy, originZ + z, (dy == colH) ? VoxelId.MossBlock : VoxelId.MossyStoneBrick);
                map.TrySetVoxel(originX + x, baseY + colH + 1, originZ + z, VoxelId.Campfire);
            }
        }
        // Broken mossy aqueduct lintels linking outer pillars
        for (int x = -7; x <= 7; x++)
        {
            if (x == 2 || x == 3) continue; // weathered ruin gap!
            map.TrySetVoxel(originX + x, baseY + 8, originZ - 7, VoxelId.MossyStoneBrick);
            map.TrySetVoxel(originX + x, baseY + 8, originZ + 7, VoxelId.MossyStoneBrick);
        }
        // Central Ancient Lantern & Emerald Altar
        for (int dz = -2; dz <= 2; dz++)
            for (int dx = -2; dx <= 2; dx++)
                map.TrySetVoxel(originX + dx, baseY + 1, originZ + dz, VoxelId.MossyStoneBrick);
        map.TrySetVoxel(originX, baseY + 2, originZ, VoxelId.EmeraldOre);
        map.TrySetVoxel(originX, baseY + 3, originZ, VoxelId.EmeraldOre);
        map.TrySetVoxel(originX, baseY + 4, originZ, VoxelId.Lantern);

        map.MarkLightingDirtyRadius(VoxelCoords.FloorDiv16(originX), VoxelCoords.FloorDiv16(originZ), radius: 2);
        return new Int3(originX, baseY, originZ);
    }
}
