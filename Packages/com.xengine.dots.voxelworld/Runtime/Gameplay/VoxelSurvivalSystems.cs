using System;
using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Unified Minecraft-style item &amp; block identifier covering placeable voxels, tiered tools,
/// weapons, smelted ores, raw materials, and consumable food.
/// Values 1..199 correspond directly to <see cref="VoxelId"/> block items; 200+ are non-block items.
/// </summary>
public enum VoxelItemId : ushort
{
    None = 0,

    // --- Placeable Block Items (mirror VoxelId numeric codes for O(1) mapping) ---
    Grass = VoxelId.Grass,
    Dirt = VoxelId.Dirt,
    Stone = VoxelId.Stone,
    Cobblestone = VoxelId.Cobblestone,
    DeepSlate = VoxelId.DeepSlate,
    Sand = VoxelId.Sand,
    Gravel = VoxelId.Gravel,
    Sandstone = VoxelId.Sandstone,
    Snow = VoxelId.Snow,
    Ice = VoxelId.Ice,
    WaterBucket = VoxelId.Water,
    OakLog = VoxelId.OakLog,
    OakLeaves = VoxelId.OakLeaves,
    BirchLog = VoxelId.BirchLog,
    OakPlanks = VoxelId.OakPlanks,
    BirchPlanks = VoxelId.BirchPlanks,
    CoalOre = VoxelId.CoalOre,
    IronOre = VoxelId.IronOre,
    GoldOre = VoxelId.GoldOre,
    DiamondOre = VoxelId.DiamondOre,
    EmeraldOre = VoxelId.EmeraldOre,
    RedstoneOre = VoxelId.RedstoneOre,
    Glowstone = VoxelId.Glowstone,
    TntBlock = VoxelId.TntBlock,
    Brick = VoxelId.Brick,
    Bookshelf = VoxelId.Bookshelf,
    CraftingTable = VoxelId.CraftingTable,
    Furnace = VoxelId.Furnace,
    Chest = VoxelId.Chest,
    Glass = VoxelId.Glass,
    Torch = VoxelId.Torch,
    Lantern = VoxelId.Lantern,
    Campfire = VoxelId.Campfire,
    OakFence = VoxelId.OakFence,
    OakStairs = VoxelId.OakStairs,
    CobbleStairs = VoxelId.CobbleStairs,
    OakSlab = VoxelId.OakSlab,
    StoneSlab = VoxelId.StoneSlab,
    Obsidian = VoxelId.Obsidian,
    OakDoor = VoxelId.OakDoorClosedNS,

    // --- Non-Block Survival Materials, Tools, Weapons & Food (200+) ---
    Stick = 200,
    Coal = 201,
    Charcoal = 202,
    RawIron = 203,
    IronIngot = 204,
    RawGold = 205,
    GoldIngot = 206,
    Diamond = 207,
    Emerald = 208,
    RedstoneDust = 209,

    WoodenPickaxe = 220,
    StonePickaxe = 221,
    IronPickaxe = 222,
    DiamondPickaxe = 223,
    WoodenAxe = 224,
    StoneAxe = 225,
    IronSword = 226,
    DiamondSword = 227,

    Apple = 240,
    Bread = 241,
    RawMutton = 242,
    CookedMutton = 243,
}

public enum ToolCategory : byte
{
    None = 0,
    Pickaxe = 1,
    Axe = 2,
    Sword = 3,
}

/// <summary>Single inventory slot storing item id, count, and optional tool durability.</summary>
public struct VoxelItemStack
{
    public VoxelItemId Item;
    public int Count;
    public int Durability;
    public int MaxDurability;

    public readonly bool IsEmpty => Item == VoxelItemId.None || Count <= 0;

    public static VoxelItemStack Empty => default;

    public static VoxelItemStack Create(VoxelItemId item, int count = 1)
    {
        if (item == VoxelItemId.None || count <= 0) return default;
        int maxDur = VoxelItemCatalog.GetMaxDurability(item);
        int maxStack = maxDur > 0 ? 1 : 64;
        return new VoxelItemStack
        {
            Item = item,
            Count = Math.Clamp(count, 1, maxStack),
            Durability = maxDur,
            MaxDurability = maxDur,
        };
    }
}

/// <summary>
/// Clean-room Minecraft item metadata, block hardness/tier rules, food nutrition, and tool multipliers.
/// </summary>
public static class VoxelItemCatalog
{
    public static bool IsPlaceableBlock(VoxelItemId item, out VoxelId blockId)
    {
        int raw = (int)item;
        if (raw > 0 && raw < (int)VoxelId.Count)
        {
            blockId = (VoxelId)raw;
            return true;
        }
        blockId = VoxelId.Air;
        return false;
    }

    public static ToolCategory GetToolCategory(VoxelItemId item) => item switch
    {
        VoxelItemId.WoodenPickaxe or VoxelItemId.StonePickaxe or VoxelItemId.IronPickaxe or VoxelItemId.DiamondPickaxe => ToolCategory.Pickaxe,
        VoxelItemId.WoodenAxe or VoxelItemId.StoneAxe => ToolCategory.Axe,
        VoxelItemId.IronSword or VoxelItemId.DiamondSword => ToolCategory.Sword,
        _ => ToolCategory.None,
    };

    /// <summary>Harvest tier: 0=Hand, 1=Wood, 2=Stone, 3=Iron, 4=Diamond.</summary>
    public static int GetToolTier(VoxelItemId item) => item switch
    {
        VoxelItemId.WoodenPickaxe or VoxelItemId.WoodenAxe => 1,
        VoxelItemId.StonePickaxe or VoxelItemId.StoneAxe => 2,
        VoxelItemId.IronPickaxe or VoxelItemId.IronSword => 3,
        VoxelItemId.DiamondPickaxe or VoxelItemId.DiamondSword => 4,
        _ => 0,
    };

    public static float GetToolSpeedMultiplier(VoxelItemId item) => item switch
    {
        VoxelItemId.WoodenPickaxe or VoxelItemId.WoodenAxe => 2.2f,
        VoxelItemId.StonePickaxe or VoxelItemId.StoneAxe => 3.8f,
        VoxelItemId.IronPickaxe => 5.5f,
        VoxelItemId.DiamondPickaxe => 8.0f,
        VoxelItemId.IronSword => 1.5f,
        VoxelItemId.DiamondSword => 1.8f,
        _ => 1.0f,
    };

    public static int GetWeaponAttackDamage(VoxelItemId item) => item switch
    {
        VoxelItemId.DiamondSword => 8,
        VoxelItemId.IronSword => 6,
        VoxelItemId.DiamondPickaxe => 5,
        VoxelItemId.IronPickaxe or VoxelItemId.StoneAxe => 4,
        VoxelItemId.StonePickaxe or VoxelItemId.WoodenAxe => 3,
        VoxelItemId.WoodenPickaxe => 2,
        _ => 1,
    };

    public static int GetMaxDurability(VoxelItemId item) => item switch
    {
        VoxelItemId.WoodenPickaxe or VoxelItemId.WoodenAxe => 60,
        VoxelItemId.StonePickaxe or VoxelItemId.StoneAxe => 132,
        VoxelItemId.IronPickaxe or VoxelItemId.IronSword => 250,
        VoxelItemId.DiamondPickaxe or VoxelItemId.DiamondSword => 1561,
        _ => 0,
    };

    public static int GetMaxStackSize(VoxelItemId item)
        => GetMaxDurability(item) > 0 || item == VoxelItemId.WaterBucket ? 1 : 64;

    public static bool IsEdible(VoxelItemId item, out int hungerRestore, out float saturationRestore)
    {
        switch (item)
        {
            case VoxelItemId.Apple: hungerRestore = 4; saturationRestore = 2.4f; return true;
            case VoxelItemId.Bread: hungerRestore = 5; saturationRestore = 6.0f; return true;
            case VoxelItemId.RawMutton: hungerRestore = 2; saturationRestore = 1.2f; return true;
            case VoxelItemId.CookedMutton: hungerRestore = 6; saturationRestore = 9.6f; return true;
            default: hungerRestore = 0; saturationRestore = 0f; return false;
        }
    }

    public static string GetDisplayName(VoxelItemId item) => item switch
    {
        VoxelItemId.WoodenPickaxe => "Wood Pick",
        VoxelItemId.StonePickaxe => "Stone Pick",
        VoxelItemId.IronPickaxe => "Iron Pick",
        VoxelItemId.DiamondPickaxe => "Diamond Pick",
        VoxelItemId.WoodenAxe => "Wood Axe",
        VoxelItemId.StoneAxe => "Stone Axe",
        VoxelItemId.IronSword => "Iron Sword",
        VoxelItemId.DiamondSword => "Diamond Sword",
        VoxelItemId.OakPlanks => "Oak Planks",
        VoxelItemId.BirchPlanks => "Birch Planks",
        VoxelItemId.OakLog => "Oak Log",
        VoxelItemId.OakDoor => "Oak Door",
        VoxelItemId.OakStairs => "Oak Stairs",
        VoxelItemId.OakFence => "Oak Fence",
        VoxelItemId.OakSlab => "Oak Slab",
        VoxelItemId.CraftingTable => "Craft Table",
        VoxelItemId.Cobblestone => "Cobble",
        VoxelItemId.WaterBucket => "Water Bucket",
        VoxelItemId.RawIron => "Raw Iron",
        VoxelItemId.IronIngot => "Iron Ingot",
        VoxelItemId.RawGold => "Raw Gold",
        VoxelItemId.GoldIngot => "Gold Ingot",
        VoxelItemId.RedstoneDust => "Redstone",
        VoxelItemId.CookedMutton => "Cooked Meat",
        VoxelItemId.RawMutton => "Raw Meat",
        VoxelItemId.TntBlock => "TNT",
        _ => item.ToString(),
    };

    public static Color GetItemIconColor(VoxelItemId item)
    {
        if (IsPlaceableBlock(item, out VoxelId blk))
            return VoxelCatalog.GetPreviewColor(blk);

        return item switch
        {
            VoxelItemId.Stick => new Color(158, 118, 72, 255),
            VoxelItemId.Coal or VoxelItemId.Charcoal => new Color(46, 48, 54, 255),
            VoxelItemId.RawIron => new Color(196, 166, 142, 255),
            VoxelItemId.IronIngot => new Color(220, 224, 230, 255),
            VoxelItemId.RawGold => new Color(230, 186, 56, 255),
            VoxelItemId.GoldIngot => new Color(252, 214, 68, 255),
            VoxelItemId.Diamond => new Color(72, 232, 236, 255),
            VoxelItemId.Emerald => new Color(46, 214, 96, 255),
            VoxelItemId.RedstoneDust => new Color(224, 42, 38, 255),
            VoxelItemId.WoodenPickaxe or VoxelItemId.WoodenAxe => new Color(172, 130, 78, 255),
            VoxelItemId.StonePickaxe or VoxelItemId.StoneAxe => new Color(148, 152, 158, 255),
            VoxelItemId.IronPickaxe or VoxelItemId.IronSword => new Color(216, 222, 230, 255),
            VoxelItemId.DiamondPickaxe or VoxelItemId.DiamondSword => new Color(64, 236, 240, 255),
            VoxelItemId.Apple => new Color(224, 44, 48, 255),
            VoxelItemId.Bread => new Color(204, 154, 78, 255),
            VoxelItemId.RawMutton => new Color(214, 108, 108, 255),
            VoxelItemId.CookedMutton => new Color(162, 92, 54, 255),
            _ => new Color(200, 200, 200, 255),
        };
    }

    /// <summary>
    /// Returns base break time in seconds (hand), preferred tool category, and minimum pickaxe tier required for drop.
    /// </summary>
    public static (float BaseSeconds, ToolCategory PreferredTool, int MinTier) GetBlockMiningProfile(VoxelId block)
    {
        if (!VoxelCatalog.IsBreakable((byte)block))
            return (float.PositiveInfinity, ToolCategory.None, 99);

        return block switch
        {
            VoxelId.TallGrass or VoxelId.Poppy or VoxelId.Dandelion or VoxelId.BlueOrchid or VoxelId.RedMushroom or VoxelId.SugarCane or VoxelId.Torch or VoxelId.TorchWallPosX or VoxelId.TorchWallNegX or VoxelId.TorchWallPosZ or VoxelId.TorchWallNegZ => (0.12f, ToolCategory.None, 0),
            VoxelId.OakLeaves or VoxelId.BirchLeaves or VoxelId.CherryLeaves or VoxelId.AutumnLeavesOrange or VoxelId.AutumnLeavesRed or VoxelId.AutumnLeavesGold or VoxelId.JungleLeaves or VoxelId.WillowLeaves or VoxelId.AcaciaLeaves or VoxelId.PalmLeaves => (0.28f, ToolCategory.None, 0),
            VoxelId.Glass => (0.35f, ToolCategory.None, 0),
            VoxelId.Dirt or VoxelId.Grass or VoxelId.Sand or VoxelId.Gravel or VoxelId.Snow or VoxelId.SwampMud or VoxelId.MossBlock or VoxelId.VolcanicAsh or VoxelId.CherryPetalGrass or VoxelId.AutumnLeafLitter or VoxelId.Mycelium => (0.45f, ToolCategory.None, 0),
            VoxelId.OakLog or VoxelId.BirchLog or VoxelId.CherryLog or VoxelId.JungleLog or VoxelId.AcaciaLog or VoxelId.OakPlanks or VoxelId.BirchPlanks or VoxelId.CraftingTable or VoxelId.Bookshelf or VoxelId.Chest or VoxelId.OakFence or VoxelId.OakStairs or VoxelId.OakStairsPosX or VoxelId.OakStairsNegX or VoxelId.OakStairsPosZ or VoxelId.OakStairsNegZ or VoxelId.OakSlab or VoxelId.OakDoorClosedNS or VoxelId.OakDoorClosedEW or VoxelId.OakDoorOpenNS or VoxelId.OakDoorOpenEW or VoxelId.Campfire => (1.25f, ToolCategory.Axe, 0),
            VoxelId.Stone or VoxelId.Cobblestone or VoxelId.Sandstone or VoxelId.Brick or VoxelId.Furnace or VoxelId.FurnaceLit or VoxelId.StoneSlab or VoxelId.CobbleStairs or VoxelId.MossyStoneBrick or VoxelId.RedMesaClay or VoxelId.OchreMesaClay or VoxelId.TerracottaBand or VoxelId.Basalt => (1.75f, ToolCategory.Pickaxe, 1),
            VoxelId.DeepSlate or VoxelId.CoalOre or VoxelId.IronOre or VoxelId.AmethystBlock or VoxelId.AmethystCrystal or VoxelId.CyanCrystal => (2.40f, ToolCategory.Pickaxe, 1),
            VoxelId.GoldOre or VoxelId.RedstoneOre or VoxelId.DiamondOre or VoxelId.EmeraldOre => (3.00f, ToolCategory.Pickaxe, 2),
            VoxelId.Obsidian => (6.00f, ToolCategory.Pickaxe, 4),
            _ => (0.75f, ToolCategory.None, 0),
        };
    }

    public static float ComputeBreakDuration(VoxelId block, VoxelItemId heldTool, bool creativeMode)
    {
        if (creativeMode) return VoxelCatalog.IsBreakable((byte)block) ? 0.01f : float.PositiveInfinity;
        var (baseSec, pref, minTier) = GetBlockMiningProfile(block);
        if (float.IsInfinity(baseSec)) return baseSec;

        ToolCategory cat = GetToolCategory(heldTool);
        int tier = GetToolTier(heldTool);
        if (pref != ToolCategory.None && cat == pref)
        {
            float mult = GetToolSpeedMultiplier(heldTool);
            if (tier < minTier) mult *= 0.45f;
            return MathF.Max(0.08f, baseSec / mult);
        }
        return minTier > 0 ? baseSec * 2.2f : baseSec;
    }

    /// <summary>Determines the survival item dropped when <paramref name="block"/> is broken with <paramref name="heldTool"/>.</summary>
    public static VoxelItemId ResolveBlockDrop(VoxelId block, VoxelItemId heldTool, bool creativeMode, uint rngHash)
    {
        var (_, pref, minTier) = GetBlockMiningProfile(block);
        if (!creativeMode && minTier > 0)
        {
            ToolCategory cat = GetToolCategory(heldTool);
            int tier = GetToolTier(heldTool);
            if (cat != pref || tier < minTier)
                return VoxelItemId.None;
        }

        return block switch
        {
            VoxelId.Grass or VoxelId.CherryPetalGrass or VoxelId.AutumnLeafLitter or VoxelId.Mycelium => VoxelItemId.Dirt,
            VoxelId.Stone => VoxelItemId.Cobblestone,
            VoxelId.CoalOre => VoxelItemId.Coal,
            VoxelId.IronOre => VoxelItemId.RawIron,
            VoxelId.GoldOre => VoxelItemId.RawGold,
            VoxelId.DiamondOre => VoxelItemId.Diamond,
            VoxelId.EmeraldOre => VoxelItemId.Emerald,
            VoxelId.RedstoneOre => VoxelItemId.RedstoneDust,
            VoxelId.FurnaceLit => VoxelItemId.Furnace,
            VoxelId.TorchWallPosX or VoxelId.TorchWallNegX or VoxelId.TorchWallPosZ or VoxelId.TorchWallNegZ => VoxelItemId.Torch,
            VoxelId.OakStairsPosX or VoxelId.OakStairsNegX or VoxelId.OakStairsPosZ or VoxelId.OakStairsNegZ => VoxelItemId.OakStairs,
            VoxelId.OakDoorClosedNS or VoxelId.OakDoorClosedEW or VoxelId.OakDoorOpenNS or VoxelId.OakDoorOpenEW => VoxelItemId.OakDoor,
            VoxelId.OakLeaves or VoxelId.BirchLeaves or VoxelId.CherryLeaves => (rngHash & 7) == 0 ? VoxelItemId.Apple : VoxelItemId.None,
            VoxelId.Glass => VoxelItemId.None,
            _ => (int)block < (int)VoxelId.Count ? (VoxelItemId)(int)block : VoxelItemId.None,
        };
    }

    public static VoxelItemId FromDroppedBlockByte(byte blockByte)
    {
        if (blockByte == 0) return VoxelItemId.None;
        return blockByte switch
        {
            (byte)VoxelId.DiamondOre => VoxelItemId.Diamond,
            (byte)VoxelId.EmeraldOre => VoxelItemId.Emerald,
            (byte)VoxelId.GoldOre => VoxelItemId.RawGold,
            (byte)VoxelId.IronOre => VoxelItemId.RawIron,
            (byte)VoxelId.CoalOre => VoxelItemId.Coal,
            (byte)VoxelId.Stone => VoxelItemId.Cobblestone,
            (byte)VoxelId.Grass => VoxelItemId.Dirt,
            (byte)VoxelId.OakDoorClosedNS or (byte)VoxelId.OakDoorClosedEW or (byte)VoxelId.OakDoorOpenNS or (byte)VoxelId.OakDoorOpenEW => VoxelItemId.OakDoor,
            _ => (VoxelItemId)blockByte,
        };
    }
}

/// <summary>
/// Full 36-slot Minecraft survival &amp; creative inventory (9 hotbar + 27 backpack) with stack merging,
/// durability tracking, and quick-craft consumption.
/// </summary>
public sealed class VoxelInventory
{
    public const int HotbarSize = 9;
    public const int TotalSlots = 36;

    private readonly VoxelItemStack[] _slots = new VoxelItemStack[TotalSlots];

    public int SelectedHotbarIndex { get; set; }
    public bool CreativeMode { get; set; } = true;

    public VoxelItemStack SelectedStack => _slots[Math.Clamp(SelectedHotbarIndex, 0, HotbarSize - 1)];
    public VoxelItemId SelectedItem => SelectedStack.Item;

    public VoxelInventory()
    {
        LoadDefaultSurvivalKit();
    }

    public void LoadDefaultSurvivalKit()
    {
        Array.Clear(_slots);
        _slots[0] = VoxelItemStack.Create(VoxelItemId.DiamondPickaxe, 1);
        _slots[1] = VoxelItemStack.Create(VoxelItemId.IronSword, 1);
        _slots[2] = VoxelItemStack.Create(VoxelItemId.Torch, 32);
        _slots[3] = VoxelItemStack.Create(VoxelItemId.OakPlanks, 32);
        _slots[4] = VoxelItemStack.Create(VoxelItemId.Cobblestone, 32);
        _slots[5] = VoxelItemStack.Create(VoxelItemId.OakStairs, 16);
        _slots[6] = VoxelItemStack.Create(VoxelItemId.OakDoor, 4);
        _slots[7] = VoxelItemStack.Create(VoxelItemId.Lantern, 8);
        _slots[8] = VoxelItemStack.Create(VoxelItemId.Bread, 8);

        // Backpack starter supplies for immediate crafting & smelting!
        _slots[9] = VoxelItemStack.Create(VoxelItemId.OakLog, 12);
        _slots[10] = VoxelItemStack.Create(VoxelItemId.Coal, 16);
        _slots[11] = VoxelItemStack.Create(VoxelItemId.RawIron, 8);
        _slots[12] = VoxelItemStack.Create(VoxelItemId.Sand, 12);
        _slots[13] = VoxelItemStack.Create(VoxelItemId.Glass, 12);
        _slots[14] = VoxelItemStack.Create(VoxelItemId.Brick, 16);
        _slots[15] = VoxelItemStack.Create(VoxelItemId.WaterBucket, 1);
        _slots[16] = VoxelItemStack.Create(VoxelItemId.TntBlock, 4);
        _slots[17] = VoxelItemStack.Create(VoxelItemId.Diamond, 4);
    }

    public ref VoxelItemStack GetSlotRef(int index) => ref _slots[Math.Clamp(index, 0, TotalSlots - 1)];
    public VoxelItemStack GetSlot(int index) => _slots[Math.Clamp(index, 0, TotalSlots - 1)];
    public void SetSlot(int index, VoxelItemStack stack) => _slots[Math.Clamp(index, 0, TotalSlots - 1)] = stack;

    public int CountOf(VoxelItemId item)
    {
        int total = 0;
        for (int i = 0; i < TotalSlots; i++)
            if (_slots[i].Item == item)
                total += _slots[i].Count;
        return total;
    }

    public int AddItem(VoxelItemId item, int count)
    {
        if (item == VoxelItemId.None || count <= 0) return 0;
        int maxStack = VoxelItemCatalog.GetMaxStackSize(item);
        int remaining = count;

        // 1. Merge into existing partial stacks first (hotbar then backpack)
        if (maxStack > 1)
        {
            for (int i = 0; i < TotalSlots && remaining > 0; i++)
            {
                if (_slots[i].Item != item || _slots[i].Count >= maxStack) continue;
                int add = Math.Min(remaining, maxStack - _slots[i].Count);
                _slots[i].Count += add;
                remaining -= add;
            }
        }

        // 2. Fill empty slots
        for (int i = 0; i < TotalSlots && remaining > 0; i++)
        {
            if (!_slots[i].IsEmpty) continue;
            int add = Math.Min(remaining, maxStack);
            _slots[i] = VoxelItemStack.Create(item, add);
            remaining -= add;
        }

        return count - remaining;
    }

    public bool ConsumeItem(VoxelItemId item, int count)
    {
        if (count <= 0) return true;
        if (CreativeMode) return true;
        if (CountOf(item) < count) return false;

        int remaining = count;
        for (int i = 0; i < TotalSlots && remaining > 0; i++)
        {
            if (_slots[i].Item != item) continue;
            int take = Math.Min(remaining, _slots[i].Count);
            _slots[i].Count -= take;
            remaining -= take;
            if (_slots[i].Count <= 0) _slots[i] = default;
        }
        return true;
    }

    public bool ConsumeSelected(int count = 1)
    {
        if (CreativeMode) return true;
        int idx = Math.Clamp(SelectedHotbarIndex, 0, HotbarSize - 1);
        if (_slots[idx].IsEmpty || _slots[idx].Count < count) return false;
        _slots[idx].Count -= count;
        if (_slots[idx].Count <= 0) _slots[idx] = default;
        return true;
    }

    public void DamageSelectedTool(int amount = 1)
    {
        if (CreativeMode || amount <= 0) return;
        int idx = Math.Clamp(SelectedHotbarIndex, 0, HotbarSize - 1);
        if (_slots[idx].MaxDurability <= 0) return;
        _slots[idx].Durability -= amount;
        if (_slots[idx].Durability <= 0)
            _slots[idx] = default;
    }
}

/// <summary>Declarative Minecraft crafting recipe.</summary>
public sealed record VoxelCraftingRecipe(
    string Name,
    VoxelItemId Output,
    int OutputCount,
    bool RequiresCraftingTable,
    (VoxelItemId Item, int Count)[] Ingredients);

/// <summary>Built-in classic Minecraft recipe book (hand 2x2 + Crafting Table 3x3).</summary>
public static class VoxelCraftingBook
{
    public static readonly VoxelCraftingRecipe[] Recipes =
    [
        new("Oak Planks x4",      VoxelItemId.OakPlanks,      4, false, [(VoxelItemId.OakLog, 1)]),
        new("Sticks x4",          VoxelItemId.Stick,          4, false, [(VoxelItemId.OakPlanks, 2)]),
        new("Crafting Table",     VoxelItemId.CraftingTable,  1, false, [(VoxelItemId.OakPlanks, 4)]),
        new("Torches x4",         VoxelItemId.Torch,          4, false, [(VoxelItemId.Coal, 1), (VoxelItemId.Stick, 1)]),
        new("Furnace",            VoxelItemId.Furnace,        1, true,  [(VoxelItemId.Cobblestone, 8)]),
        new("Oak Chest",          VoxelItemId.Chest,          1, true,  [(VoxelItemId.OakPlanks, 8)]),
        new("Oak Door x3",        VoxelItemId.OakDoor,        3, true,  [(VoxelItemId.OakPlanks, 6)]),
        new("Oak Stairs x4",      VoxelItemId.OakStairs,      4, true,  [(VoxelItemId.OakPlanks, 6)]),
        new("Oak Fence x3",       VoxelItemId.OakFence,       3, true,  [(VoxelItemId.OakPlanks, 4), (VoxelItemId.Stick, 2)]),
        new("Oak Slab x6",        VoxelItemId.OakSlab,        6, true,  [(VoxelItemId.OakPlanks, 3)]),
        new("Iron Lantern",       VoxelItemId.Lantern,        1, true,  [(VoxelItemId.IronIngot, 4), (VoxelItemId.Torch, 1)]),
        new("Campfire",           VoxelItemId.Campfire,       1, true,  [(VoxelItemId.OakLog, 3), (VoxelItemId.Stick, 3), (VoxelItemId.Coal, 1)]),
        new("Wooden Pickaxe",     VoxelItemId.WoodenPickaxe,  1, true,  [(VoxelItemId.OakPlanks, 3), (VoxelItemId.Stick, 2)]),
        new("Stone Pickaxe",      VoxelItemId.StonePickaxe,   1, true,  [(VoxelItemId.Cobblestone, 3), (VoxelItemId.Stick, 2)]),
        new("Iron Pickaxe",       VoxelItemId.IronPickaxe,    1, true,  [(VoxelItemId.IronIngot, 3), (VoxelItemId.Stick, 2)]),
        new("Diamond Pickaxe",    VoxelItemId.DiamondPickaxe, 1, true,  [(VoxelItemId.Diamond, 3), (VoxelItemId.Stick, 2)]),
        new("Stone Axe",          VoxelItemId.StoneAxe,       1, true,  [(VoxelItemId.Cobblestone, 3), (VoxelItemId.Stick, 2)]),
        new("Iron Sword",         VoxelItemId.IronSword,      1, true,  [(VoxelItemId.IronIngot, 2), (VoxelItemId.Stick, 1)]),
        new("Diamond Sword",      VoxelItemId.DiamondSword,   1, true,  [(VoxelItemId.Diamond, 2), (VoxelItemId.Stick, 1)]),
        new("TNT Block",          VoxelItemId.TntBlock,       1, true,  [(VoxelItemId.Sand, 4), (VoxelItemId.Coal, 4)]),
    ];

    public static bool CanCraft(VoxelInventory inv, VoxelCraftingRecipe recipe, bool nearCraftingTable)
    {
        if (recipe.RequiresCraftingTable && !nearCraftingTable && !inv.CreativeMode)
            return false;
        if (inv.CreativeMode) return true;
        foreach (var (item, count) in recipe.Ingredients)
            if (inv.CountOf(item) < count)
                return false;
        return true;
    }

    public static bool TryCraft(VoxelInventory inv, int recipeIndex, bool nearCraftingTable)
    {
        if ((uint)recipeIndex >= (uint)Recipes.Length) return false;
        VoxelCraftingRecipe r = Recipes[recipeIndex];
        if (!CanCraft(inv, r, nearCraftingTable)) return false;

        if (!inv.CreativeMode)
        {
            foreach (var (item, count) in r.Ingredients)
                inv.ConsumeItem(item, count);
        }
        inv.AddItem(r.Output, r.OutputCount);
        return true;
    }
}

/// <summary>
/// Live Minecraft Furnace smelting state machine: burns Coal/Charcoal/Wood fuel to smelt
/// Raw Iron -> Iron Ingot, Raw Gold -> Gold Ingot, Sand -> Glass, Cobblestone -> Stone, Raw Mutton -> Cooked Mutton.
/// </summary>
public sealed class VoxelFurnaceState
{
    public const float SmeltDurationSeconds = 4.0f;

    public Int3 CellPosition;
    public bool HasWorldFurnace;
    public VoxelItemStack InputSlot;
    public VoxelItemStack FuelSlot;
    public VoxelItemStack OutputSlot;
    public float BurnTimeRemaining;
    public float BurnTimeMax;
    public float SmeltProgress;

    public bool IsLit => BurnTimeRemaining > 0.01f;
    public float SmeltFraction => Math.Clamp(SmeltProgress / SmeltDurationSeconds, 0f, 1f);

    public static bool TryGetSmeltOutput(VoxelItemId input, out VoxelItemId output)
    {
        switch (input)
        {
            case VoxelItemId.RawIron: output = VoxelItemId.IronIngot; return true;
            case VoxelItemId.RawGold: output = VoxelItemId.GoldIngot; return true;
            case VoxelItemId.Sand: output = VoxelItemId.Glass; return true;
            case VoxelItemId.Cobblestone: output = VoxelItemId.Stone; return true;
            case VoxelItemId.OakLog: output = VoxelItemId.Charcoal; return true;
            case VoxelItemId.RawMutton: output = VoxelItemId.CookedMutton; return true;
            default: output = VoxelItemId.None; return false;
        }
    }

    public static float GetFuelBurnSeconds(VoxelItemId fuel) => fuel switch
    {
        VoxelItemId.Coal or VoxelItemId.Charcoal => 32.0f,
        VoxelItemId.OakLog or VoxelItemId.OakPlanks => 12.0f,
        VoxelItemId.Stick => 4.0f,
        _ => 0f,
    };

    public bool TryLoadFromInventory(VoxelInventory inv)
    {
        bool loadedAny = false;
        if (InputSlot.IsEmpty)
        {
            VoxelItemId[] smeltables = [VoxelItemId.RawIron, VoxelItemId.RawGold, VoxelItemId.RawMutton, VoxelItemId.Sand, VoxelItemId.Cobblestone, VoxelItemId.OakLog];
            foreach (VoxelItemId s in smeltables)
            {
                int avail = inv.CountOf(s);
                if (avail > 0)
                {
                    int take = Math.Min(avail, 8);
                    inv.ConsumeItem(s, take);
                    InputSlot = VoxelItemStack.Create(s, take);
                    loadedAny = true;
                    break;
                }
            }
        }
        if (FuelSlot.IsEmpty)
        {
            VoxelItemId[] fuels = [VoxelItemId.Coal, VoxelItemId.Charcoal, VoxelItemId.OakPlanks];
            foreach (VoxelItemId f in fuels)
            {
                int avail = inv.CountOf(f);
                if (avail > 0)
                {
                    int take = Math.Min(avail, 4);
                    inv.ConsumeItem(f, take);
                    FuelSlot = VoxelItemStack.Create(f, take);
                    loadedAny = true;
                    break;
                }
            }
        }
        return loadedAny;
    }

    public int CollectOutput(VoxelInventory inv)
    {
        if (OutputSlot.IsEmpty) return 0;
        int added = inv.AddItem(OutputSlot.Item, OutputSlot.Count);
        OutputSlot.Count -= added;
        if (OutputSlot.Count <= 0) OutputSlot = default;
        return added;
    }

    public bool Update(float dt, VoxelWorldMap? worldMap = null)
    {
        bool wasLit = IsLit;
        if (BurnTimeRemaining > 0f)
            BurnTimeRemaining = MathF.Max(0f, BurnTimeRemaining - dt);

        VoxelItemId outId = VoxelItemId.None;
        bool canSmelt = !InputSlot.IsEmpty
            && TryGetSmeltOutput(InputSlot.Item, out outId)
            && (OutputSlot.IsEmpty || (OutputSlot.Item == outId && OutputSlot.Count < 64));

        if (canSmelt && BurnTimeRemaining <= 0f && !FuelSlot.IsEmpty)
        {
            float burn = GetFuelBurnSeconds(FuelSlot.Item);
            if (burn > 0f)
            {
                BurnTimeRemaining = burn;
                BurnTimeMax = burn;
                FuelSlot.Count--;
                if (FuelSlot.Count <= 0) FuelSlot = default;
            }
        }

        if (canSmelt && BurnTimeRemaining > 0f)
        {
            SmeltProgress += dt;
            if (SmeltProgress >= SmeltDurationSeconds)
            {
                SmeltProgress -= SmeltDurationSeconds;
                InputSlot.Count--;
                if (InputSlot.Count <= 0) InputSlot = default;
                if (OutputSlot.IsEmpty) OutputSlot = VoxelItemStack.Create(outId, 1);
                else OutputSlot.Count++;
            }
        }
        else
        {
            SmeltProgress = MathF.Max(0f, SmeltProgress - dt * 2f);
        }

        bool nowLit = IsLit;
        if (HasWorldFurnace && worldMap != null && nowLit != wasLit)
        {
            byte cur = worldMap.GetVoxel(CellPosition.X, CellPosition.Y, CellPosition.Z);
            if (cur == (byte)VoxelId.Furnace || cur == (byte)VoxelId.FurnaceLit)
                worldMap.TrySetVoxel(CellPosition.X, CellPosition.Y, CellPosition.Z, nowLit ? VoxelId.FurnaceLit : VoxelId.Furnace);
        }
        return nowLit != wasLit;
    }
}

/// <summary>
/// Player survival vitals: 20 HP (10 hearts), 20 Hunger (10 drumsticks), Saturation, Breath, XP,
/// fall damage, hazard burn damage, hunger drain, and natural regeneration.
/// </summary>
public sealed class VoxelPlayerVitals
{
    public const int MaxHealth = 20;
    public const int MaxHunger = 20;
    public const int MaxBreath = 10;

    public float Health { get; set; } = MaxHealth;
    public float Hunger { get; set; } = MaxHunger;
    public float Saturation { get; set; } = 6.0f;
    public float Breath { get; set; } = MaxBreath;
    public int XpLevel { get; set; } = 1;
    public float XpProgress { get; set; } = 0.25f;
    public float HurtFlashTimer { get; private set; }
    public float InvulnerableTimer { get; private set; }
    public bool IsDead => Health <= 0f;

    private float _regenTimer;
    private float _exhaustion;
    private float _hazardTickTimer;
    private float _fallPeakY;
    private bool _wasAirborne;

    public void AddExhaustion(float amount)
    {
        _exhaustion += amount;
        while (_exhaustion >= 4.0f)
        {
            _exhaustion -= 4.0f;
            if (Saturation > 0f) Saturation = MathF.Max(0f, Saturation - 1.0f);
            else Hunger = MathF.Max(0f, Hunger - 1.0f);
        }
    }

    public void AddXp(float amount)
    {
        XpProgress += amount;
        while (XpProgress >= 1.0f)
        {
            XpProgress -= 1.0f;
            XpLevel++;
        }
    }

    public bool TryEat(VoxelItemId item)
    {
        if (Hunger >= MaxHunger - 0.05f) return false;
        if (!VoxelItemCatalog.IsEdible(item, out int h, out float sat)) return false;
        Hunger = MathF.Min(MaxHunger, Hunger + h);
        Saturation = MathF.Min(Hunger, Saturation + sat);
        return true;
    }

    public bool ApplyDamage(float amount, bool ignoreInvuln = false)
    {
        if (amount <= 0f || (!ignoreInvuln && InvulnerableTimer > 0f)) return false;
        Health = MathF.Max(0f, Health - amount);
        HurtFlashTimer = 0.35f;
        InvulnerableTimer = 0.55f;
        return true;
    }

    public void Respawn()
    {
        Health = MaxHealth;
        Hunger = MaxHunger;
        Saturation = 6.0f;
        Breath = MaxBreath;
        HurtFlashTimer = 0f;
        InvulnerableTimer = 1.5f;
        _wasAirborne = false;
    }

    public bool Update(in VoxelWorldMapReader map, Float3 footPos, bool grounded, bool creativeOrFly, bool sprinting, float dt)
    {
        if (HurtFlashTimer > 0f) HurtFlashTimer = MathF.Max(0f, HurtFlashTimer - dt);
        if (InvulnerableTimer > 0f) InvulnerableTimer = MathF.Max(0f, InvulnerableTimer - dt);
        if (creativeOrFly)
        {
            _wasAirborne = false;
            Breath = MaxBreath;
            return false;
        }

        bool tookDamage = false;

        // 1. Fall damage when landing from > 3.5 blocks!
        if (!grounded)
        {
            if (!_wasAirborne) { _wasAirborne = true; _fallPeakY = footPos.Y; }
            else if (footPos.Y > _fallPeakY) _fallPeakY = footPos.Y;
        }
        else if (_wasAirborne)
        {
            _wasAirborne = false;
            float fallDist = _fallPeakY - footPos.Y;
            if (fallDist > 3.5f)
            {
                byte landingBlock = map.GetVoxel((int)MathF.Floor(footPos.X), (int)MathF.Floor(footPos.Y), (int)MathF.Floor(footPos.Z));
                if (!VoxelCatalog.IsWater(landingBlock))
                    tookDamage |= ApplyDamage(MathF.Floor(fallDist - 3.0f));
            }
        }

        // 2. Underwater breath & lava/campfire hazard check
        int fx = (int)MathF.Floor(footPos.X);
        int fy = (int)MathF.Floor(footPos.Y);
        int fz = (int)MathF.Floor(footPos.Z);
        byte feetBlk = map.GetVoxel(fx, fy, fz);
        byte eyeBlk = map.GetVoxel(fx, (int)MathF.Floor(footPos.Y + 1.55f), fz);

        if (VoxelCatalog.IsWater(eyeBlk))
        {
            Breath = MathF.Max(0f, Breath - dt * 0.8f);
            if (Breath <= 0f)
            {
                _hazardTickTimer += dt;
                if (_hazardTickTimer >= 1.0f) { _hazardTickTimer = 0f; tookDamage |= ApplyDamage(2f); }
            }
        }
        else
        {
            Breath = MathF.Min(MaxBreath, Breath + dt * 3.0f);
        }

        if (VoxelCatalog.IsLava(feetBlk) || feetBlk == (byte)VoxelId.Campfire)
        {
            _hazardTickTimer += dt;
            if (_hazardTickTimer >= 0.6f)
            {
                _hazardTickTimer = 0f;
                tookDamage |= ApplyDamage(VoxelCatalog.IsLava(feetBlk) ? 4f : 1f);
            }
        }

        // 3. Hunger exhaustion & natural regeneration
        if (sprinting) AddExhaustion(dt * 0.35f);
        if (Hunger >= 18f && Health > 0f && Health < MaxHealth)
        {
            _regenTimer += dt;
            if (_regenTimer >= 2.2f)
            {
                _regenTimer = 0f;
                Health = MathF.Min(MaxHealth, Health + 1f);
                AddExhaustion(1.5f);
            }
        }
        else if (Hunger <= 0f && Health > 1f)
        {
            _regenTimer += dt;
            if (_regenTimer >= 4.0f) { _regenTimer = 0f; tookDamage |= ApplyDamage(1f); }
        }

        return tookDamage;
    }
}

/// <summary>
/// Progressive block-mining state machine driving 0..9 visual break-crack stages, tool speed,
/// particle chips, and survival block-drop completion.
/// </summary>
public sealed class VoxelMiningTracker
{
    public bool IsMining { get; private set; }
    public Int3 TargetCell { get; private set; }
    public VoxelId TargetBlock { get; private set; }
    public float Progress { get; private set; } // 0..1
    public int CrackStage => IsMining ? Math.Clamp((int)(Progress * 10f), 0, 9) : -1;

    private float _chipTimer;

    public void Reset()
    {
        IsMining = false;
        Progress = 0f;
        _chipTimer = 0f;
    }

    public bool UpdateMining(
        bool holdingDig,
        bool hasHit,
        in VoxelRaycastHit hit,
        VoxelItemId heldItem,
        bool creativeMode,
        float dt,
        out bool emitChipPulse)
    {
        emitChipPulse = false;
        if (!holdingDig || !hasHit || !VoxelCatalog.IsBreakable((byte)hit.Block))
        {
            Reset();
            return false;
        }

        if (!IsMining || TargetCell != hit.HitCell || TargetBlock != hit.Block)
        {
            IsMining = true;
            TargetCell = hit.HitCell;
            TargetBlock = hit.Block;
            Progress = 0f;
            _chipTimer = 0f;
        }

        float duration = VoxelItemCatalog.ComputeBreakDuration(hit.Block, heldItem, creativeMode);
        if (float.IsInfinity(duration))
        {
            Reset();
            return false;
        }

        Progress += dt / MathF.Max(0.01f, duration);
        _chipTimer += dt;
        if (_chipTimer >= 0.16f)
        {
            _chipTimer = 0f;
            emitChipPulse = true;
        }

        if (Progress >= 1.0f)
        {
            Reset();
            return true;
        }
        return false;
    }
}
