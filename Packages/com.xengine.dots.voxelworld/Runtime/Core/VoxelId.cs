using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Clean-room 1-byte voxel block identifiers covering classic voxel sandbox terrain, ores,
/// flowing water/lava levels, functional craft/storage blocks, light sources, non-cube shapes,
/// and alpha-cutout flora.
/// </summary>
public enum VoxelId : byte
{
    Air = 0,
    Grass = 1,
    Dirt = 2,
    Stone = 3,
    Cobblestone = 4,
    DeepSlate = 5,
    Bedrock = 6,
    Sand = 7,
    Gravel = 8,
    Sandstone = 9,
    Snow = 10,
    Ice = 11,
    Water = 12,          // Source water (level 0)
    OakLog = 13,
    OakLeaves = 14,      // Fancy alpha-cutout leaves
    BirchLog = 15,
    BirchLeaves = 16,    // Fancy alpha-cutout leaves
    OakPlanks = 17,
    CoalOre = 18,
    IronOre = 19,
    GoldOre = 20,
    DiamondOre = 21,
    Glowstone = 22,
    Cactus = 23,
    RedMesaClay = 24,
    OchreMesaClay = 25,
    TerracottaBand = 26,
    TntBlock = 27,

    // --- Classic MC-Style Building, Functional, Light, Non-Cube & Flora Blocks ---
    Brick = 28,
    Bookshelf = 29,
    CraftingTable = 30,
    Furnace = 31,
    FurnaceLit = 32,     // Emissive hearth (light 13)
    Chest = 33,
    Glass = 34,          // Transparent cutout glass
    BirchPlanks = 35,
    EmeraldOre = 36,
    RedstoneOre = 37,
    Lava = 38,           // Source lava (emissive 15, liquid)
    Torch = 39,          // Floor torch (emissive 14)
    TorchWallPosX = 40,  // Mounted on -X wall facing +X
    TorchWallNegX = 41,  // Mounted on +X wall facing -X
    TorchWallPosZ = 42,  // Mounted on -Z wall facing +Z
    TorchWallNegZ = 43,  // Mounted on +Z wall facing -Z
    Lantern = 44,        // Iron lantern (emissive 15)
    Campfire = 45,       // Crossed logs + glowing ember pit (emissive 15)
    OakFence = 46,       // Auto-connecting wooden fence
    OakStairs = 47,      // Classic 2-step oak stairs
    CobbleStairs = 48,   // Classic 2-step cobblestone stairs
    OakSlab = 49,        // Lower-half oak slab
    StoneSlab = 50,      // Lower-half stone slab
    TallGrass = 51,      // Alpha-cutout X-cross wild grass
    Poppy = 52,          // Alpha-cutout X-cross red poppy
    Dandelion = 53,      // Alpha-cutout X-cross yellow dandelion
    BlueOrchid = 54,     // Alpha-cutout X-cross blue orchid
    RedMushroom = 55,    // Alpha-cutout X-cross red spotted mushroom
    SugarCane = 56,      // Alpha-cutout X-cross riverside reed

    // --- Flowing Liquid Levels (zero extra slab memory!) ---
    WaterFlow1 = 57,
    WaterFlow2 = 58,
    WaterFlow3 = 59,
    WaterFlow4 = 60,
    WaterFlow5 = 61,
    WaterFlow6 = 62,
    WaterFlow7 = 63,
    WaterFalling = 64,   // Vertical waterfall cascade
    LavaFlow1 = 65,
    LavaFlow2 = 66,
    LavaFlow3 = 67,

    // --- Extended 20-Biome Continental Environment Blocks (68..99) ---
    CherryLog = 68,
    CherryLeaves = 69,
    CherryPetalGrass = 70,
    AutumnLeavesOrange = 71,
    AutumnLeavesRed = 72,
    AutumnLeavesGold = 73,
    AutumnLeafLitter = 74,
    BambooStalk = 75,
    JungleLog = 76,
    JungleLeaves = 77,
    SwampMud = 78,
    MossBlock = 79,
    WillowLeaves = 80,
    AcaciaLog = 81,
    AcaciaLeaves = 82,
    PalmLeaves = 83,
    SaltCrust = 84,
    PinkSaltBlock = 85,
    Mycelium = 86,
    MushroomStem = 87,
    GiantRedMushroomCap = 88,
    GiantBrownMushroomCap = 89,
    AmethystBlock = 90,
    AmethystCrystal = 91,     // Glowing purple crystal spire block (emissive 13)
    CyanCrystal = 92,         // Glowing cyan crystal spire block (emissive 14)
    PackedIce = 93,
    BlueIce = 94,
    Basalt = 95,
    MagmaRock = 96,           // Cracked glowing volcanic magma rock (emissive 14)
    Obsidian = 97,
    VolcanicAsh = 98,
    MossyStoneBrick = 99,

    // --- 4-Way Directional Stairs & Interactive Wooden Doors (100..107) ---
    OakStairsPosX = 100,
    OakStairsNegX = 101,
    OakStairsPosZ = 102,
    OakStairsNegZ = 103,
    OakDoorClosedNS = 104,    // Solid closed wooden door blocking Z axis
    OakDoorClosedEW = 105,    // Solid closed wooden door blocking X axis
    OakDoorOpenNS = 106,      // Swung open along side wall (passable!)
    OakDoorOpenEW = 107,      // Swung open along side wall (passable!)

    Count = 108,
}

/// <summary>Geometry class used by <see cref="GreedyMeshingJob"/> to emit cubes, cutouts, liquids, or custom procedural meshes.</summary>
public enum VoxelShape : byte
{
    Empty = 0,
    OpaqueCube = 1,
    CutoutCube = 2,      // Leaves, Glass (renders in alpha-cutout pass)
    Liquid = 3,          // Water / Lava (renders in translucent liquid pass)
    CrossFlora = 4,      // TallGrass, Poppy, Dandelion, BlueOrchid, RedMushroom, SugarCane
    TorchFloor = 5,
    TorchWallPosX = 6,
    TorchWallNegX = 7,
    TorchWallPosZ = 8,
    TorchWallNegZ = 9,
    Lantern = 10,
    Campfire = 11,
    Fence = 12,
    Stairs = 13,         // Default +Z ascending stairs
    SlabBottom = 14,
    StairsPosX = 15,
    StairsNegX = 16,
    StairsPosZ = 17,
    StairsNegZ = 18,
    DoorClosedNS = 19,
    DoorClosedEW = 20,
    DoorOpenNS = 21,
    DoorOpenEW = 22,
}

/// <summary>20 distinct biome environments blended across the infinite procedural voxel continent.</summary>
public enum VoxelBiome : byte
{
    Plains = 0,
    Forest = 1,
    Desert = 2,
    Alpine = 3,
    RedMesa = 4,
    SnowTundra = 5,
    DungeonRuins = 6,
    CherryGrove = 7,
    AutumnWoods = 8,
    BambooJungle = 9,
    SwampMarsh = 10,
    SavannaPlateau = 11,
    DesertOasis = 12,
    SaltFlats = 13,
    MushroomIsland = 14,
    CrystalHighlands = 15,
    IceSpikes = 16,
    VolcanicCaldera = 17,
    AshenWasteland = 18,
    AncientMossyRuins = 19,
    Count = 20,
}

/// <summary>Cardinal face directions matching greedy-meshing axis order.</summary>
public static class VoxelFace
{
    public const int PosX = 0;
    public const int NegX = 1;
    public const int PosY = 2;
    public const int NegY = 3;
    public const int PosZ = 4;
    public const int NegZ = 5;
}

/// <summary>
/// Lock-free, L1-cache-friendly metadata tables for all <see cref="VoxelId"/> block types.
/// Safe to read concurrently from any parallel <c>IJobParallelFor</c> or <c>IJobChunk</c> worker.
/// </summary>
public static unsafe class VoxelCatalog
{
    public const int BlockCount = (int)VoxelId.Count;

    // 52 Texture2DArray slice indices (crisp 16x16 / 32x32 pixel-art layers).
    public const int SliceGrassTop = 0;
    public const int SliceGrassSide = 1;
    public const int SliceDirt = 2;
    public const int SliceStone = 3;
    public const int SliceCobblestone = 4;
    public const int SliceDeepSlate = 5;
    public const int SliceBedrock = 6;
    public const int SliceSand = 7;
    public const int SliceGravel = 8;
    public const int SliceSandstoneTop = 9;
    public const int SliceSandstoneSide = 10;
    public const int SliceSnow = 11;
    public const int SliceIce = 12;
    public const int SliceWater = 13;
    public const int SliceOakLogTop = 14;
    public const int SliceOakLogSide = 15;
    public const int SliceOakLeaves = 16;
    public const int SliceBirchLogSide = 17;
    public const int SliceBirchLeaves = 18;
    public const int SliceOakPlanks = 19;
    public const int SliceCoalOre = 20;
    public const int SliceIronOre = 21;
    public const int SliceGoldOre = 22;
    public const int SliceDiamondOre = 23;
    public const int SliceGlowstone = 24;
    public const int SliceCactusTop = 25;
    public const int SliceCactusSide = 26;
    public const int SliceRedMesaClay = 27;
    public const int SliceOchreMesaClay = 28;
    public const int SliceTerracottaBand = 29;
    public const int SliceTntTop = 30;
    public const int SliceTntSide = 31;

    // New MC-style textures (32..51)
    public const int SliceBrick = 32;
    public const int SliceBookshelf = 33;
    public const int SliceCraftingTop = 34;
    public const int SliceCraftingSide = 35;
    public const int SliceFurnaceFront = 36;
    public const int SliceFurnaceLitFront = 37;
    public const int SliceFurnaceSide = 38;
    public const int SliceChestFront = 39;
    public const int SliceChestTop = 40;
    public const int SliceGlass = 41;
    public const int SliceBirchPlanks = 42;
    public const int SliceEmeraldOre = 43;
    public const int SliceRedstoneOre = 44;
    public const int SliceLava = 45;
    public const int SliceTallGrass = 46;
    public const int SlicePoppy = 47;
    public const int SliceDandelion = 48;
    public const int SliceBlueOrchid = 49;
    public const int SliceRedMushroom = 50;
    public const int SliceSugarCane = 51;
    public const int SliceLanternSide = 52;
    public const int SliceTorchEmber = 53;
    public const int SliceCampfireEmber = 54;

    // Extended 20-biome block texture layers (55..86)
    public const int SliceCherryLogSide = 55;
    public const int SliceCherryLeaves = 56;
    public const int SliceCherryPetalGrass = 57;
    public const int SliceAutumnLeavesOrange = 58;
    public const int SliceAutumnLeavesRed = 59;
    public const int SliceAutumnLeavesGold = 60;
    public const int SliceAutumnLeafLitter = 61;
    public const int SliceBambooStalk = 62;
    public const int SliceJungleLogSide = 63;
    public const int SliceJungleLeaves = 64;
    public const int SliceSwampMud = 65;
    public const int SliceMossBlock = 66;
    public const int SliceWillowLeaves = 67;
    public const int SliceAcaciaLogSide = 68;
    public const int SliceAcaciaLeaves = 69;
    public const int SlicePalmLeaves = 70;
    public const int SliceSaltCrust = 71;
    public const int SlicePinkSaltBlock = 72;
    public const int SliceMyceliumTop = 73;
    public const int SliceMyceliumSide = 74;
    public const int SliceMushroomStem = 75;
    public const int SliceGiantRedMushroomCap = 76;
    public const int SliceGiantBrownMushroomCap = 77;
    public const int SliceAmethystBlock = 78;
    public const int SliceAmethystCrystal = 79;
    public const int SliceCyanCrystal = 80;
    public const int SlicePackedIce = 81;
    public const int SliceBlueIce = 82;
    public const int SliceBasalt = 83;
    public const int SliceMagmaRock = 84;
    public const int SliceObsidian = 85;
    public const int SliceVolcanicAsh = 86;
    public const int SliceMossyStoneBrick = 87;
    public const int SliceOakDoor = 88;
    public const int TextureLayerCount = 89;

    // Single contiguous 3 KiB Pinned Object Heap (POH) LUT block (48 L1 cache lines):
    // [0..255]=Flags, [256..511]=Shape, [512..767]=Emission, [768..1023]=Opacity, [1024..3071]=FaceSlices[8*256]
    // Eliminates ALL managed array bounds checks & face-direction branches in parallel Burst/DOTS kernels!
    private static readonly byte[] s_lutBlock = GC.AllocateArray<byte>(256 * 12, pinned: true);
    internal static readonly byte* FlagsPtr;
    internal static readonly byte* ShapePtr;
    internal static readonly byte* EmissionPtr;
    internal static readonly byte* OpacityPtr;
    internal static readonly byte* FaceSlicePtr; // indexed by ((face & 7) << 8) | id
    private static readonly uint[] s_previewRgba = new uint[256];

    internal const byte FlagSolid = 1 << 0;
    internal const byte FlagOpaque = 1 << 1;
    internal const byte FlagLiquid = 1 << 2;
    internal const byte FlagGravity = 1 << 3;
    internal const byte FlagBiomeTintTop = 1 << 4;
    internal const byte FlagBiomeTintAll = 1 << 5;
    internal const byte FlagBreakable = 1 << 6;
    internal const byte FlagLava = 1 << 7;

    static VoxelCatalog()
    {
        byte* basePtr = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(s_lutBlock));
        FlagsPtr = basePtr;
        ShapePtr = basePtr + 256;
        EmissionPtr = basePtr + 512;
        OpacityPtr = basePtr + 768;
        FaceSlicePtr = basePtr + 1024;
        Register(VoxelId.Air, 0, VoxelShape.Empty, 0, 0, 0, 0, 0, 0, PackRgba(0, 0, 0, 0));
        Register(VoxelId.Grass, FlagSolid | FlagOpaque | FlagBiomeTintTop | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceGrassTop, SliceGrassSide, SliceGrassSide, SliceDirt, PackRgba(92, 178, 72, 255));
        Register(VoxelId.Dirt, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceDirt, SliceDirt, SliceDirt, SliceDirt, PackRgba(142, 102, 72, 255));
        Register(VoxelId.Stone, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceStone, SliceStone, SliceStone, SliceStone, PackRgba(136, 138, 142, 255));
        Register(VoxelId.Cobblestone, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceCobblestone, SliceCobblestone, SliceCobblestone, SliceCobblestone, PackRgba(120, 122, 126, 255));
        Register(VoxelId.DeepSlate, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceDeepSlate, SliceDeepSlate, SliceDeepSlate, SliceDeepSlate, PackRgba(78, 82, 92, 255));
        Register(VoxelId.Bedrock, FlagSolid | FlagOpaque, VoxelShape.OpaqueCube, 0, 15,
            SliceBedrock, SliceBedrock, SliceBedrock, SliceBedrock, PackRgba(44, 44, 48, 255));
        Register(VoxelId.Sand, FlagSolid | FlagOpaque | FlagGravity | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceSand, SliceSand, SliceSand, SliceSand, PackRgba(226, 206, 142, 255));
        Register(VoxelId.Gravel, FlagSolid | FlagOpaque | FlagGravity | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceGravel, SliceGravel, SliceGravel, SliceGravel, PackRgba(132, 128, 124, 255));
        Register(VoxelId.Sandstone, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceSandstoneTop, SliceSandstoneSide, SliceSandstoneSide, SliceSandstoneTop, PackRgba(214, 188, 128, 255));
        Register(VoxelId.Snow, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceSnow, SliceSnow, SliceSnow, SliceSnow, PackRgba(240, 246, 252, 255));
        Register(VoxelId.Ice, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 2,
            SliceIce, SliceIce, SliceIce, SliceIce, PackRgba(156, 210, 244, 255));
        Register(VoxelId.Water, FlagLiquid, VoxelShape.Liquid, 0, 2,
            SliceWater, SliceWater, SliceWater, SliceWater, PackRgba(42, 122, 198, 205));
        Register(VoxelId.OakLog, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOakLogTop, SliceOakLogSide, SliceOakLogSide, SliceOakLogTop, PackRgba(114, 80, 48, 255));
        Register(VoxelId.OakLeaves, FlagSolid | FlagBiomeTintAll | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceOakLeaves, SliceOakLeaves, SliceOakLeaves, SliceOakLeaves, PackRgba(64, 148, 56, 255));
        Register(VoxelId.BirchLog, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOakLogTop, SliceBirchLogSide, SliceBirchLogSide, SliceOakLogTop, PackRgba(222, 218, 208, 255));
        Register(VoxelId.BirchLeaves, FlagSolid | FlagBiomeTintAll | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceBirchLeaves, SliceBirchLeaves, SliceBirchLeaves, SliceBirchLeaves, PackRgba(106, 174, 72, 255));
        Register(VoxelId.OakPlanks, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(176, 134, 84, 255));
        Register(VoxelId.CoalOre, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceCoalOre, SliceCoalOre, SliceCoalOre, SliceCoalOre, PackRgba(82, 84, 88, 255));
        Register(VoxelId.IronOre, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceIronOre, SliceIronOre, SliceIronOre, SliceIronOre, PackRgba(168, 148, 134, 255));
        Register(VoxelId.GoldOre, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 2, 15,
            SliceGoldOre, SliceGoldOre, SliceGoldOre, SliceGoldOre, PackRgba(230, 196, 68, 255));
        Register(VoxelId.DiamondOre, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 4, 15,
            SliceDiamondOre, SliceDiamondOre, SliceDiamondOre, SliceDiamondOre, PackRgba(74, 224, 228, 255));
        Register(VoxelId.Glowstone, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 15, 15,
            SliceGlowstone, SliceGlowstone, SliceGlowstone, SliceGlowstone, PackRgba(255, 220, 118, 255));
        Register(VoxelId.Cactus, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceCactusTop, SliceCactusSide, SliceCactusSide, SliceCactusTop, PackRgba(62, 138, 62, 255));
        Register(VoxelId.RedMesaClay, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceRedMesaClay, SliceRedMesaClay, SliceRedMesaClay, SliceRedMesaClay, PackRgba(182, 88, 58, 255));
        Register(VoxelId.OchreMesaClay, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOchreMesaClay, SliceOchreMesaClay, SliceOchreMesaClay, SliceOchreMesaClay, PackRgba(204, 136, 72, 255));
        Register(VoxelId.TerracottaBand, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceTerracottaBand, SliceTerracottaBand, SliceTerracottaBand, SliceTerracottaBand, PackRgba(158, 72, 52, 255));
        Register(VoxelId.TntBlock, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceTntTop, SliceTntSide, SliceTntSide, SliceTntTop, PackRgba(212, 54, 46, 255));

        // --- Classic MC Functional, Building, Lighting, Non-Cube & Flora Blocks ---
        Register(VoxelId.Brick, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceBrick, SliceBrick, SliceBrick, SliceBrick, PackRgba(168, 78, 62, 255));
        Register(VoxelId.Bookshelf, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOakPlanks, SliceBookshelf, SliceBookshelf, SliceOakPlanks, PackRgba(152, 108, 64, 255));
        Register(VoxelId.CraftingTable, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceCraftingTop, SliceCraftingSide, SliceCraftingSide, SliceOakPlanks, PackRgba(168, 118, 68, 255));
        Register(VoxelId.Furnace, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceFurnaceSide, SliceFurnaceSide, SliceFurnaceFront, SliceFurnaceSide, PackRgba(124, 124, 128, 255));
        Register(VoxelId.FurnaceLit, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 13, 15,
            SliceFurnaceSide, SliceFurnaceSide, SliceFurnaceLitFront, SliceFurnaceSide, PackRgba(224, 132, 54, 255));
        Register(VoxelId.Chest, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceChestTop, SliceChestTop, SliceChestFront, SliceChestTop, PackRgba(168, 114, 52, 255));
        Register(VoxelId.Glass, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 0,
            SliceGlass, SliceGlass, SliceGlass, SliceGlass, PackRgba(196, 232, 246, 160));
        Register(VoxelId.BirchPlanks, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceBirchPlanks, SliceBirchPlanks, SliceBirchPlanks, SliceBirchPlanks, PackRgba(214, 198, 150, 255));
        Register(VoxelId.EmeraldOre, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 3, 15,
            SliceEmeraldOre, SliceEmeraldOre, SliceEmeraldOre, SliceEmeraldOre, PackRgba(44, 212, 92, 255));
        Register(VoxelId.RedstoneOre, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 6, 15,
            SliceRedstoneOre, SliceRedstoneOre, SliceRedstoneOre, SliceRedstoneOre, PackRgba(220, 42, 42, 255));
        Register(VoxelId.Lava, FlagLiquid | FlagLava, VoxelShape.Liquid, 15, 0,
            SliceLava, SliceLava, SliceLava, SliceLava, PackRgba(255, 112, 24, 255));

        Register(VoxelId.Torch, FlagBreakable, VoxelShape.TorchFloor, 14, 0,
            SliceTorchEmber, SliceOakLogSide, SliceOakLogSide, SliceOakLogSide, PackRgba(255, 206, 86, 255));
        Register(VoxelId.TorchWallPosX, FlagBreakable, VoxelShape.TorchWallPosX, 14, 0,
            SliceTorchEmber, SliceOakLogSide, SliceOakLogSide, SliceOakLogSide, PackRgba(255, 206, 86, 255));
        Register(VoxelId.TorchWallNegX, FlagBreakable, VoxelShape.TorchWallNegX, 14, 0,
            SliceTorchEmber, SliceOakLogSide, SliceOakLogSide, SliceOakLogSide, PackRgba(255, 206, 86, 255));
        Register(VoxelId.TorchWallPosZ, FlagBreakable, VoxelShape.TorchWallPosZ, 14, 0,
            SliceTorchEmber, SliceOakLogSide, SliceOakLogSide, SliceOakLogSide, PackRgba(255, 206, 86, 255));
        Register(VoxelId.TorchWallNegZ, FlagBreakable, VoxelShape.TorchWallNegZ, 14, 0,
            SliceTorchEmber, SliceOakLogSide, SliceOakLogSide, SliceOakLogSide, PackRgba(255, 206, 86, 255));

        Register(VoxelId.Lantern, FlagBreakable, VoxelShape.Lantern, 15, 0,
            SliceDeepSlate, SliceLanternSide, SliceLanternSide, SliceDeepSlate, PackRgba(255, 198, 76, 255));
        Register(VoxelId.Campfire, FlagBreakable, VoxelShape.Campfire, 15, 0,
            SliceCampfireEmber, SliceOakLogSide, SliceOakLogSide, SliceOakLogSide, PackRgba(255, 126, 36, 255));
        Register(VoxelId.OakFence, FlagSolid | FlagBreakable, VoxelShape.Fence, 0, 0,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(172, 130, 80, 255));
        Register(VoxelId.OakStairs, FlagSolid | FlagBreakable, VoxelShape.Stairs, 0, 0,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(176, 134, 84, 255));
        Register(VoxelId.CobbleStairs, FlagSolid | FlagBreakable, VoxelShape.Stairs, 0, 0,
            SliceCobblestone, SliceCobblestone, SliceCobblestone, SliceCobblestone, PackRgba(122, 124, 128, 255));
        Register(VoxelId.OakSlab, FlagSolid | FlagBreakable, VoxelShape.SlabBottom, 0, 0,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(176, 134, 84, 255));
        Register(VoxelId.StoneSlab, FlagSolid | FlagBreakable, VoxelShape.SlabBottom, 0, 0,
            SliceStone, SliceStone, SliceStone, SliceStone, PackRgba(140, 142, 146, 255));

        Register(VoxelId.TallGrass, FlagBreakable | FlagBiomeTintAll, VoxelShape.CrossFlora, 0, 0,
            SliceTallGrass, SliceTallGrass, SliceTallGrass, SliceTallGrass, PackRgba(82, 168, 64, 255));
        Register(VoxelId.Poppy, FlagBreakable, VoxelShape.CrossFlora, 0, 0,
            SlicePoppy, SlicePoppy, SlicePoppy, SlicePoppy, PackRgba(224, 46, 46, 255));
        Register(VoxelId.Dandelion, FlagBreakable, VoxelShape.CrossFlora, 0, 0,
            SliceDandelion, SliceDandelion, SliceDandelion, SliceDandelion, PackRgba(246, 212, 44, 255));
        Register(VoxelId.BlueOrchid, FlagBreakable, VoxelShape.CrossFlora, 0, 0,
            SliceBlueOrchid, SliceBlueOrchid, SliceBlueOrchid, SliceBlueOrchid, PackRgba(58, 164, 242, 255));
        Register(VoxelId.RedMushroom, FlagBreakable, VoxelShape.CrossFlora, 0, 0,
            SliceRedMushroom, SliceRedMushroom, SliceRedMushroom, SliceRedMushroom, PackRgba(212, 44, 38, 255));
        Register(VoxelId.SugarCane, FlagBreakable, VoxelShape.CrossFlora, 0, 0,
            SliceSugarCane, SliceSugarCane, SliceSugarCane, SliceSugarCane, PackRgba(124, 198, 92, 255));

        // Flowing water levels 1..7 & vertical waterfall cascade
        for (int lv = (int)VoxelId.WaterFlow1; lv <= (int)VoxelId.WaterFalling; lv++)
        {
            Register((VoxelId)lv, FlagLiquid, VoxelShape.Liquid, 0, 2,
                SliceWater, SliceWater, SliceWater, SliceWater, PackRgba(42, 122, 198, 200));
        }

        // Flowing lava levels 1..3
        for (int lv = (int)VoxelId.LavaFlow1; lv <= (int)VoxelId.LavaFlow3; lv++)
        {
            Register((VoxelId)lv, FlagLiquid | FlagLava, VoxelShape.Liquid, 15, 0,
                SliceLava, SliceLava, SliceLava, SliceLava, PackRgba(255, 112, 24, 255));
        }

        // --- Extended 20-Biome Continental Environment Blocks (68..99) ---
        Register(VoxelId.CherryLog, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOakLogTop, SliceCherryLogSide, SliceCherryLogSide, SliceOakLogTop, PackRgba(74, 46, 56, 255));
        Register(VoxelId.CherryLeaves, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceCherryLeaves, SliceCherryLeaves, SliceCherryLeaves, SliceCherryLeaves, PackRgba(246, 166, 202, 255));
        Register(VoxelId.CherryPetalGrass, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceCherryPetalGrass, SliceGrassSide, SliceGrassSide, SliceDirt, PackRgba(178, 198, 134, 255));

        Register(VoxelId.AutumnLeavesOrange, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceAutumnLeavesOrange, SliceAutumnLeavesOrange, SliceAutumnLeavesOrange, SliceAutumnLeavesOrange, PackRgba(226, 118, 36, 255));
        Register(VoxelId.AutumnLeavesRed, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceAutumnLeavesRed, SliceAutumnLeavesRed, SliceAutumnLeavesRed, SliceAutumnLeavesRed, PackRgba(196, 46, 38, 255));
        Register(VoxelId.AutumnLeavesGold, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceAutumnLeavesGold, SliceAutumnLeavesGold, SliceAutumnLeavesGold, SliceAutumnLeavesGold, PackRgba(238, 190, 44, 255));
        Register(VoxelId.AutumnLeafLitter, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceAutumnLeafLitter, SliceDirt, SliceDirt, SliceDirt, PackRgba(176, 108, 48, 255));

        Register(VoxelId.BambooStalk, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceBambooStalk, SliceBambooStalk, SliceBambooStalk, SliceBambooStalk, PackRgba(96, 178, 62, 255));
        Register(VoxelId.JungleLog, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOakLogTop, SliceJungleLogSide, SliceJungleLogSide, SliceOakLogTop, PackRgba(96, 78, 46, 255));
        Register(VoxelId.JungleLeaves, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceJungleLeaves, SliceJungleLeaves, SliceJungleLeaves, SliceJungleLeaves, PackRgba(38, 146, 52, 255));

        Register(VoxelId.SwampMud, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceSwampMud, SliceSwampMud, SliceSwampMud, SliceSwampMud, PackRgba(72, 66, 58, 255));
        Register(VoxelId.MossBlock, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceMossBlock, SliceMossBlock, SliceMossBlock, SliceMossBlock, PackRgba(82, 128, 54, 255));
        Register(VoxelId.WillowLeaves, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceWillowLeaves, SliceWillowLeaves, SliceWillowLeaves, SliceWillowLeaves, PackRgba(78, 118, 66, 255));

        Register(VoxelId.AcaciaLog, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceOakLogTop, SliceAcaciaLogSide, SliceAcaciaLogSide, SliceOakLogTop, PackRgba(114, 106, 98, 255));
        Register(VoxelId.AcaciaLeaves, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SliceAcaciaLeaves, SliceAcaciaLeaves, SliceAcaciaLeaves, SliceAcaciaLeaves, PackRgba(136, 156, 58, 255));
        Register(VoxelId.PalmLeaves, FlagSolid | FlagBreakable, VoxelShape.CutoutCube, 0, 1,
            SlicePalmLeaves, SlicePalmLeaves, SlicePalmLeaves, SlicePalmLeaves, PackRgba(72, 168, 66, 255));

        Register(VoxelId.SaltCrust, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceSaltCrust, SliceSaltCrust, SliceSaltCrust, SliceSaltCrust, PackRgba(234, 236, 240, 255));
        Register(VoxelId.PinkSaltBlock, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SlicePinkSaltBlock, SlicePinkSaltBlock, SlicePinkSaltBlock, SlicePinkSaltBlock, PackRgba(238, 198, 206, 255));

        Register(VoxelId.Mycelium, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceMyceliumTop, SliceMyceliumSide, SliceMyceliumSide, SliceDirt, PackRgba(124, 104, 126, 255));
        Register(VoxelId.MushroomStem, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceMushroomStem, SliceMushroomStem, SliceMushroomStem, SliceMushroomStem, PackRgba(220, 212, 196, 255));
        Register(VoxelId.GiantRedMushroomCap, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceGiantRedMushroomCap, SliceGiantRedMushroomCap, SliceGiantRedMushroomCap, SliceMushroomStem, PackRgba(206, 46, 42, 255));
        Register(VoxelId.GiantBrownMushroomCap, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceGiantBrownMushroomCap, SliceGiantBrownMushroomCap, SliceGiantBrownMushroomCap, SliceMushroomStem, PackRgba(158, 114, 78, 255));

        Register(VoxelId.AmethystBlock, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceAmethystBlock, SliceAmethystBlock, SliceAmethystBlock, SliceAmethystBlock, PackRgba(136, 78, 196, 255));
        Register(VoxelId.AmethystCrystal, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 13, 15,
            SliceAmethystCrystal, SliceAmethystCrystal, SliceAmethystCrystal, SliceAmethystCrystal, PackRgba(196, 112, 255, 255));
        Register(VoxelId.CyanCrystal, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 14, 15,
            SliceCyanCrystal, SliceCyanCrystal, SliceCyanCrystal, SliceCyanCrystal, PackRgba(76, 236, 248, 255));

        Register(VoxelId.PackedIce, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SlicePackedIce, SlicePackedIce, SlicePackedIce, SlicePackedIce, PackRgba(134, 184, 240, 255));
        Register(VoxelId.BlueIce, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 4, 15,
            SliceBlueIce, SliceBlueIce, SliceBlueIce, SliceBlueIce, PackRgba(88, 152, 244, 255));

        Register(VoxelId.Basalt, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceBasalt, SliceBasalt, SliceBasalt, SliceBasalt, PackRgba(62, 62, 68, 255));
        Register(VoxelId.MagmaRock, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 14, 15,
            SliceMagmaRock, SliceMagmaRock, SliceMagmaRock, SliceMagmaRock, PackRgba(236, 102, 28, 255));
        Register(VoxelId.Obsidian, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceObsidian, SliceObsidian, SliceObsidian, SliceObsidian, PackRgba(34, 24, 52, 255));
        Register(VoxelId.VolcanicAsh, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceVolcanicAsh, SliceVolcanicAsh, SliceVolcanicAsh, SliceVolcanicAsh, PackRgba(118, 116, 122, 255));

        Register(VoxelId.MossyStoneBrick, FlagSolid | FlagOpaque | FlagBreakable, VoxelShape.OpaqueCube, 0, 15,
            SliceMossyStoneBrick, SliceMossyStoneBrick, SliceMossyStoneBrick, SliceMossyStoneBrick, PackRgba(106, 128, 94, 255));

        // --- 4-Way Directional Stairs & Interactive Wooden Doors ---
        Register(VoxelId.OakStairsPosX, FlagSolid | FlagBreakable, VoxelShape.StairsPosX, 0, 0,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(172, 134, 86, 255));
        Register(VoxelId.OakStairsNegX, FlagSolid | FlagBreakable, VoxelShape.StairsNegX, 0, 0,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(172, 134, 86, 255));
        Register(VoxelId.OakStairsPosZ, FlagSolid | FlagBreakable, VoxelShape.StairsPosZ, 0, 0,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(172, 134, 86, 255));
        Register(VoxelId.OakStairsNegZ, FlagSolid | FlagBreakable, VoxelShape.StairsNegZ, 0, 0,
            SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, SliceOakPlanks, PackRgba(172, 134, 86, 255));

        Register(VoxelId.OakDoorClosedNS, FlagSolid | FlagBreakable, VoxelShape.DoorClosedNS, 0, 0,
            SliceOakPlanks, SliceOakDoor, SliceOakDoor, SliceOakPlanks, PackRgba(158, 118, 72, 255));
        Register(VoxelId.OakDoorClosedEW, FlagSolid | FlagBreakable, VoxelShape.DoorClosedEW, 0, 0,
            SliceOakPlanks, SliceOakDoor, SliceOakDoor, SliceOakPlanks, PackRgba(158, 118, 72, 255));
        Register(VoxelId.OakDoorOpenNS, FlagBreakable, VoxelShape.DoorOpenNS, 0, 0,
            SliceOakPlanks, SliceOakDoor, SliceOakDoor, SliceOakPlanks, PackRgba(158, 118, 72, 255));
        Register(VoxelId.OakDoorOpenEW, FlagBreakable, VoxelShape.DoorOpenEW, 0, 0,
            SliceOakPlanks, SliceOakDoor, SliceOakDoor, SliceOakPlanks, PackRgba(158, 118, 72, 255));
    }

    private static void Register(
        VoxelId id,
        byte flags,
        VoxelShape shape,
        byte emission,
        byte opacity,
        int top,
        int side,
        int front,
        int bottom,
        uint rgba)
    {
        int i = (int)id;
        FlagsPtr[i] = flags;
        ShapePtr[i] = (byte)shape;
        EmissionPtr[i] = emission;
        OpacityPtr[i] = opacity;
        FaceSlicePtr[(VoxelFace.PosX << 8) | i] = (byte)side;
        FaceSlicePtr[(VoxelFace.NegX << 8) | i] = (byte)side;
        FaceSlicePtr[(VoxelFace.PosY << 8) | i] = (byte)top;
        FaceSlicePtr[(VoxelFace.NegY << 8) | i] = (byte)bottom;
        FaceSlicePtr[(VoxelFace.PosZ << 8) | i] = (byte)front;
        FaceSlicePtr[(VoxelFace.NegZ << 8) | i] = (byte)side;
        FaceSlicePtr[(6 << 8) | i] = (byte)side;
        FaceSlicePtr[(7 << 8) | i] = (byte)side;
        s_previewRgba[i] = rgba;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint PackRgba(byte r, byte g, byte b, byte a)
        => (uint)r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VoxelShape GetShape(byte id) => (VoxelShape)ShapePtr[id];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSolid(byte id) => (FlagsPtr[id] & FlagSolid) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSolid(VoxelId id) => (FlagsPtr[(byte)id] & FlagSolid) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsOpaque(byte id) => (FlagsPtr[id] & FlagOpaque) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLiquid(byte id) => (FlagsPtr[id] & FlagLiquid) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsWater(byte id) => (FlagsPtr[id] & (FlagLiquid | FlagLava)) == FlagLiquid;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLava(byte id) => (FlagsPtr[id] & FlagLava) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsGravityBlock(byte id) => (FlagsPtr[id] & FlagGravity) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsBreakable(byte id) => (FlagsPtr[id] & FlagBreakable) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsTorch(byte id) => id >= (byte)VoxelId.Torch && id <= (byte)VoxelId.TorchWallNegZ;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsDoor(byte id) => id >= (byte)VoxelId.OakDoorClosedNS && id <= (byte)VoxelId.OakDoorOpenEW;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VoxelId ToggleDoor(VoxelId id) => id switch
    {
        VoxelId.OakDoorClosedNS => VoxelId.OakDoorOpenNS,
        VoxelId.OakDoorOpenNS => VoxelId.OakDoorClosedNS,
        VoxelId.OakDoorClosedEW => VoxelId.OakDoorOpenEW,
        VoxelId.OakDoorOpenEW => VoxelId.OakDoorClosedEW,
        _ => id,
    };

    /// <summary>Selects a 4-way oriented stair variant matching the player's horizontal forward direction.</summary>
    public static VoxelId OrientStairs(Float3 forward)
    {
        if (MathF.Abs(forward.X) >= MathF.Abs(forward.Z))
            return forward.X >= 0f ? VoxelId.OakStairsPosX : VoxelId.OakStairsNegX;
        return forward.Z >= 0f ? VoxelId.OakStairsPosZ : VoxelId.OakStairsNegZ;
    }

    /// <summary>Selects a closed wooden door orientation facing the player.</summary>
    public static VoxelId OrientDoor(Float3 forward)
        => MathF.Abs(forward.Z) >= MathF.Abs(forward.X) ? VoxelId.OakDoorClosedNS : VoxelId.OakDoorClosedEW;

    /// <summary>
    /// Returns per-slice PBR surface material parameters (Roughness, Specular/Metallic F0, Micro-Bump Strength,
    /// Subsurface Backscatter) packed into 0..255 bytes for the Vibrant Visuals shader LUT.
    /// </summary>
    public static (byte Roughness, byte Metallic, byte Bump, byte Sss) GetPbrMaterial(int slice) => slice switch
    {
        // Glossy translucent / crystalline / reflective surfaces
        SliceWater => (24, 18, 80, 140),
        SliceIce or SlicePackedIce or SliceBlueIce => (36, 48, 95, 165),
        SliceGlass => (20, 64, 24, 40),
        SliceObsidian => (48, 120, 110, 0),
        SliceAmethystBlock => (64, 110, 140, 45),
        SliceAmethystCrystal or SliceCyanCrystal => (38, 165, 155, 120),
        SliceSaltCrust or SlicePinkSaltBlock => (95, 42, 110, 30),

        // Sparkling metallic & gemstone ores
        SliceDiamondOre or SliceEmeraldOre => (72, 155, 150, 0),
        SliceGoldOre or SliceIronOre => (82, 168, 155, 0),
        SliceRedstoneOre or SliceCoalOre => (115, 78, 145, 0),
        SliceGlowstone or SliceLanternSide or SliceMagmaRock or SliceLava => (90, 64, 120, 90),

        // Foliage & flora with sunlit subsurface translucency!
        SliceOakLeaves or SliceBirchLeaves or SliceCherryLeaves
            or SliceAutumnLeavesOrange or SliceAutumnLeavesRed or SliceAutumnLeavesGold
            or SliceJungleLeaves or SliceWillowLeaves or SliceAcaciaLeaves or SlicePalmLeaves => (178, 12, 105, 195),
        SliceTallGrass or SlicePoppy or SliceDandelion or SliceBlueOrchid
            or SliceRedMushroom or SliceSugarCane or SliceBambooStalk => (168, 10, 80, 185),

        // Soft snow & organic matte turf with crisp subtle relief
        SliceSnow => (148, 36, 65, 85),
        SliceGrassTop or SliceCherryPetalGrass or SliceMossBlock or SliceMyceliumTop => (212, 8, 90, 35),
        SliceSand => (196, 18, 85, 0),
        SliceSwampMud => (96, 28, 105, 0),

        // Architectural wood, masonry, bricks & stone with crisp 3D micro-bump relief
        SliceBrick or SliceCobblestone or SliceMossyStoneBrick or SliceSandstoneSide or SliceSandstoneTop => (188, 14, 165, 0),
        SliceOakPlanks or SliceBirchPlanks or SliceOakDoor or SliceBookshelf or SliceCraftingTop or SliceCraftingSide => (174, 16, 138, 0),
        SliceOakLogSide or SliceBirchLogSide or SliceCherryLogSide or SliceJungleLogSide or SliceAcaciaLogSide => (204, 10, 160, 0),
        SliceChestFront or SliceChestTop or SliceFurnaceFront or SliceFurnaceLitFront => (152, 42, 140, 0),
        SliceStone or SliceDeepSlate or SliceBasalt or SliceRedMesaClay or SliceOchreMesaClay or SliceTerracottaBand => (192, 16, 135, 0),

        _ => (205, 12, 95, 0),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte GetLightEmission(byte id) => EmissionPtr[id];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte GetLightOpacity(byte id) => OpacityPtr[id];

    /// <summary>Returns 0 for source liquid, 1..7 for flowing water (1..3 lava), 8 for vertical waterfall.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetLiquidLevel(byte id)
    {
        if (id == (byte)VoxelId.Water || id == (byte)VoxelId.Lava) return 0;
        if (id >= (byte)VoxelId.WaterFlow1 && id <= (byte)VoxelId.WaterFlow7) return id - (byte)VoxelId.WaterFlow1 + 1;
        if (id == (byte)VoxelId.WaterFalling) return 8;
        if (id >= (byte)VoxelId.LavaFlow1 && id <= (byte)VoxelId.LavaFlow3) return id - (byte)VoxelId.LavaFlow1 + 1;
        return -1;
    }

    /// <summary>Returns the top surface height [0.16..1.0] for source, sloped flowing, or falling water/lava.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float GetLiquidHeight(byte id)
    {
        int lv = GetLiquidLevel(id);
        if (lv == 8) return 1.0f; // Waterfall fills full vertical column
        if (lv <= 0) return 0.88f; // Classic MC source water surface height (14/16)
        if (IsLava(id)) return MathF.Max(0.24f, 0.88f - lv * 0.20f);
        return MathF.Max(0.14f, 0.88f - lv * 0.105f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte GetFaceSlice(byte id, int face)
        => FaceSlicePtr[((face & 7) << 8) | id];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsBiomeTinted(byte id, int face)
    {
        byte f = FlagsPtr[id];
        return (f & FlagBiomeTintAll) != 0 || (face == VoxelFace.PosY && (f & FlagBiomeTintTop) != 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Color GetPreviewColor(VoxelId id)
    {
        uint p = s_previewRgba[(byte)id];
        return new Color((byte)(p & 0xFF), (byte)((p >> 8) & 0xFF), (byte)((p >> 16) & 0xFF), (byte)((p >> 24) & 0xFF));
    }

    /// <summary>Iconic MC-style 9-slot hotbar including Torch, Water, OakPlanks, OakStairs, OakDoor, Glass, Brick, Lantern, TNT.</summary>
    public static readonly VoxelId[] HotbarBlocks =
    [
        VoxelId.Torch,
        VoxelId.Water,
        VoxelId.OakPlanks,
        VoxelId.OakStairs,
        VoxelId.OakDoorClosedNS,
        VoxelId.Glass,
        VoxelId.Brick,
        VoxelId.Lantern,
        VoxelId.TntBlock,
    ];
}
