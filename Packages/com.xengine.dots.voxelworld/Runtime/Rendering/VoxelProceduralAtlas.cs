using System;
using System.Runtime.CompilerServices;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Unified cohesive 16x16-&gt;32x32 clean-room pixel-art <see cref="Texture2DArray"/> atlas builder
/// covering all 89 Minecraft-style voxel layers + companion 128x1 PBR Material LUT
/// (Roughness, Metallic/F0, Micro-Bump Strength, Subsurface Translucency).
///
/// Design goals (Modern MC 1.14+ / Vibrant Visuals art direction):
/// - Harmonious, low-saturation natural color palette across every biome (no clashing neon/AI pastel seams).
/// - Crisp 16x16 pixel density with subtle organic tonal transitions so greedy-merged terrain tiles seamlessly.
/// - Split biome-tint ready GrassSide &amp; grayscale tint-mask GrassTop/Leaves for 0-seam slope matching.
/// - Full GPU mipmap chain generated post-upload (<c>LinearMipmapLinear</c> min / <c>Nearest</c> mag / <c>Repeat</c>).
/// </summary>
public static class VoxelProceduralAtlas
{
    public const int TileSize = 32;
    public const int LayerBytes = TileSize * TileSize * 4;
    public const int LayerCount = VoxelCatalog.TextureLayerCount;
    public const int MaterialLutWidth = 128;

    /// <summary>Builds all 89 deterministic 32x32 RGBA8 pixel-art layers in a single unified art style.</summary>
    public static byte[] BuildAllLayersRgba(bool loadExternalSheets = false)
    {
        _ = loadExternalSheets; // Unified clean-room 16x16 palette eliminates mismatched AI/procedural art seams.
        byte[] all = new byte[LayerCount * LayerBytes];
        for (int layer = 0; layer < LayerCount; layer++)
            PaintLayer(all.AsSpan(layer * LayerBytes, LayerBytes), layer);
        return all;
    }

    /// <summary>Uploads all 89 layers into a GPU <see cref="Texture2DArray"/> with full post-upload mipmaps.</summary>
    public static Texture2DArray CreateTexture2DArray()
    {
        byte[] rgba = BuildAllLayersRgba(loadExternalSheets: false);
        var tex = new Texture2DArray(
            (uint)TileSize,
            (uint)TileSize,
            (uint)LayerCount,
            generateMipmaps: false,
            imageFormat: TextureImageFormat.Color4b);
        tex.Name = "DotsVoxelMcStyleAtlas";
        tex.SetData<byte>(rgba.AsMemory());
        tex.GenerateMipmaps();
        tex.SetTextureFilters(TextureMin.LinearMipmapLinear, TextureMag.Nearest);
        tex.SetWrapModes(TextureWrap.Repeat, TextureWrap.Repeat);
        return tex;
    }

    /// <summary>
    /// Builds the 128x1 RGBA8 PBR material lookup texture indexed by texture slice:
    /// R=Roughness, G=Metallic/F0, B=Micro-Bump Strength, A=Subsurface Translucency.
    /// </summary>
    public static Texture2D CreateMaterialLutTexture()
    {
        byte[] rgba = new byte[MaterialLutWidth * 4];
        for (int slice = 0; slice < MaterialLutWidth; slice++)
        {
            var (rough, metal, bump, sss) = slice < LayerCount
                ? VoxelCatalog.GetPbrMaterial(slice)
                : ((byte)205, (byte)12, (byte)95, (byte)0);
            int o = slice * 4;
            rgba[o + 0] = rough;
            rgba[o + 1] = metal;
            rgba[o + 2] = bump;
            rgba[o + 3] = sss;
        }
        var lut = new Texture2D((uint)MaterialLutWidth, 1, false, TextureImageFormat.Color4b);
        lut.Name = "DotsVoxelPbrMaterialLut";
        lut.SetData<byte>(rgba.AsMemory());
        lut.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        lut.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
        return lut;
    }

    // =========================================================================
    // Harmonious Modern MC 16x16 Pixel Art Recipes (All 89 Layers, 2x -> 32x32)
    // =========================================================================

    private static void PaintLayer(Span<byte> dst, int layer)
    {
        for (int y = 0; y < TileSize; y++)
        {
            int py = y >> 1;
            for (int x = 0; x < TileSize; x++)
            {
                (byte r, byte g, byte b, byte a) = SamplePixel(layer, x >> 1, py);
                int idx = (y * TileSize + x) * 4;
                dst[idx + 0] = r;
                dst[idx + 1] = g;
                dst[idx + 2] = b;
                dst[idx + 3] = a;
            }
        }
    }

    private static (byte r, byte g, byte b, byte a) SamplePixel(int layer, int x, int y)
    {
        uint h = Hash(x, y, layer * 97 + 13);
        int n = (int)(h & 23) - 12;

        return layer switch
        {
            // --- Core Natural Terrain (Harmonious Jappa-style 16x16 Palette) ---
            VoxelCatalog.SliceGrassTop => GrassTopPixel(x, y, n, h),
            VoxelCatalog.SliceGrassSide => GrassSidePixel(x, y, n, h),
            VoxelCatalog.SliceDirt => DirtPixel(x, y, n),
            VoxelCatalog.SliceStone => StonePixel(x, y, n, 134, 136, 140),
            VoxelCatalog.SliceCobblestone => CobblePixel(x, y, n),
            VoxelCatalog.SliceDeepSlate => DeepSlatePixel(x, y, n),
            VoxelCatalog.SliceBedrock =>
                ((Hash(x, y, 701) & 3) == 0) ? Rgb(28, 28, 32) : Rgb(64 + n, 64 + n, 68 + n),

            VoxelCatalog.SliceSand => SandPixel(x, y, n, h),
            VoxelCatalog.SliceGravel =>
                ((h & 7) == 0) ? Rgb(94, 92, 90) : ((h & 7) == 1 ? Rgb(168, 164, 158) : Rgb(132 + n, 128 + n, 124 + n)),
            VoxelCatalog.SliceSandstoneTop => SandstoneTopPixel(x, y, n),
            VoxelCatalog.SliceSandstoneSide => SandstoneSidePixel(x, y, n),
            VoxelCatalog.SliceSnow => SnowPixel(x, y, n, h),
            VoxelCatalog.SliceIce => IcePixel(x, y, n, 146, 198, 236, 224, 244, 255),
            VoxelCatalog.SliceWater => WaterCausticPixel(x, y, n),

            // --- Classic Harmonious Wood & Foliage ---
            VoxelCatalog.SliceOakLogTop => LogRingPixel(x, y, n),
            VoxelCatalog.SliceOakLogSide => BarkPixel(x, y, n, 114, 88, 56, 76, 56, 34),
            VoxelCatalog.SliceOakLeaves => CutoutLeavesMaskPixel(x, y, n, h, 142),
            VoxelCatalog.SliceBirchLeaves => CutoutLeavesMaskPixel(x, y, n, h, 160),
            VoxelCatalog.SliceBirchLogSide =>
                ((y % 5 == 1) && ((x + y * 3) % 7 < 3))
                    ? Rgb(56, 54, 52)
                    : Rgb(224 + n / 2, 220 + n / 2, 212 + n / 2),
            VoxelCatalog.SliceOakPlanks => PlanksPixel(x, y, n, 174, 138, 88, 124, 94, 56),
            VoxelCatalog.SliceBirchPlanks => PlanksPixel(x, y, n, 206, 192, 146, 162, 148, 108),

            // --- Sparkling Mineral Ores & Emissives ---
            VoxelCatalog.SliceCoalOre => OrePixel(x, y, n, 32, 34, 38),
            VoxelCatalog.SliceIronOre => OrePixel(x, y, n, 214, 184, 154),
            VoxelCatalog.SliceGoldOre => OrePixel(x, y, n, 244, 204, 72),
            VoxelCatalog.SliceDiamondOre => OrePixel(x, y, n, 76, 228, 232),
            VoxelCatalog.SliceEmeraldOre => OrePixel(x, y, n, 52, 212, 104),
            VoxelCatalog.SliceRedstoneOre => OrePixel(x, y, n, 216, 48, 46),
            VoxelCatalog.SliceGlowstone => GlowstonePixel(x, y, n),
            VoxelCatalog.SliceLava => LavaPixel(x, y, n),

            VoxelCatalog.SliceCactusTop =>
                (x == 0 || x == 15 || y == 0 || y == 15) ? Rgb(56, 108, 54) : Rgb(92 + n / 2, 148 + n / 2, 76 + n / 2),
            VoxelCatalog.SliceCactusSide =>
                (x % 4 == 0) ? Rgb(54, 106, 52)
                             : (((x % 4 == 2) && (y % 4 == 1)) ? Rgb(182, 198, 134) : Rgb(82 + n / 2, 138 + n / 2, 68 + n / 2)),

            // --- Earthy Natural Terracotta Canyon Palette (No Neon Red!) ---
            VoxelCatalog.SliceRedMesaClay => MesaStrataPixel(x, y, n, h, 174, 92, 62, 138, 68, 46),
            VoxelCatalog.SliceOchreMesaClay => MesaStrataPixel(x, y, n, h, 198, 144, 88, 166, 114, 64),
            VoxelCatalog.SliceTerracottaBand => TerracottaBandPixel(x, y, n),

            VoxelCatalog.SliceTntTop =>
                (x >= 5 && x <= 10 && y >= 5 && y <= 10)
                    ? Rgb(52, 52, 56)
                    : ((x + y) % 2 == 0 ? Rgb(188, 60, 50) : Rgb(158, 46, 38)),
            VoxelCatalog.SliceTntSide =>
                (y >= 5 && y <= 10)
                    ? (((x == 4 || x == 8 || x == 12) && y >= 6 && y <= 9) ? Rgb(42, 42, 46) : Rgb(232, 228, 220))
                    : ((x % 3 == 0) ? Rgb(158, 46, 38) : Rgb(196 + n / 3, 64 + n / 3, 52 + n / 3)),

            // --- Classic MC Architectural, Functional & Flora Pixel Art ---
            VoxelCatalog.SliceBrick => BrickPixel(x, y, n),
            VoxelCatalog.SliceBookshelf => BookshelfPixel(x, y, n),
            VoxelCatalog.SliceCraftingTop => CraftingTopPixel(x, y, n),
            VoxelCatalog.SliceCraftingSide => CraftingSidePixel(x, y, n),
            VoxelCatalog.SliceFurnaceFront => FurnaceFrontPixel(x, y, n, lit: false),
            VoxelCatalog.SliceFurnaceLitFront => FurnaceFrontPixel(x, y, n, lit: true),
            VoxelCatalog.SliceFurnaceSide => FurnaceSidePixel(x, y, n),
            VoxelCatalog.SliceChestFront => ChestFrontPixel(x, y, n),
            VoxelCatalog.SliceChestTop => ChestTopPixel(x, y, n),
            VoxelCatalog.SliceGlass => GlassPixel(x, y),
            VoxelCatalog.SliceOakDoor => OakDoorPixel(x, y, n),

            VoxelCatalog.SliceTallGrass => TallGrassSprite(x, y, n),
            VoxelCatalog.SlicePoppy => FlowerSprite(x, y, 214, 52, 52, 162, 32, 34),
            VoxelCatalog.SliceDandelion => FlowerSprite(x, y, 242, 210, 62, 208, 168, 38),
            VoxelCatalog.SliceBlueOrchid => FlowerSprite(x, y, 76, 174, 236, 48, 132, 206),
            VoxelCatalog.SliceRedMushroom => RedMushroomSprite(x, y),
            VoxelCatalog.SliceSugarCane => SugarCaneSprite(x, y, n),

            VoxelCatalog.SliceLanternSide => LanternSidePixel(x, y, n),
            VoxelCatalog.SliceTorchEmber => TorchEmberPixel(x, y),
            VoxelCatalog.SliceCampfireEmber => CampfireEmberPixel(x, y, n),

            // --- Extended 20-Biome Harmonious 16x16 Pixel Art (Slices 55..87) ---
            VoxelCatalog.SliceCherryLogSide => BarkPixel(x, y, n, 84, 56, 66, 56, 36, 44),
            VoxelCatalog.SliceCherryLeaves => CherryLeavesPixel(x, y, n, h),
            VoxelCatalog.SliceCherryPetalGrass => CherryPetalGrassPixel(x, y, n, h),

            VoxelCatalog.SliceAutumnLeavesOrange => CutoutLeavesPixel(x, y, n, 208, 118, 48),
            VoxelCatalog.SliceAutumnLeavesRed => CutoutLeavesPixel(x, y, n, 178, 56, 48),
            VoxelCatalog.SliceAutumnLeavesGold => CutoutLeavesPixel(x, y, n, 218, 178, 62),
            VoxelCatalog.SliceAutumnLeafLitter => AutumnLeafLitterPixel(x, y, n, h),

            VoxelCatalog.SliceBambooStalk => BambooStalkPixel(x, y, n),
            VoxelCatalog.SliceJungleLogSide => JungleBarkPixel(x, y, n, h),
            VoxelCatalog.SliceJungleLeaves => CutoutLeavesPixel(x, y, n, 58, 136, 62),

            VoxelCatalog.SliceSwampMud => SwampMudPixel(x, y, n, h),
            VoxelCatalog.SliceMossBlock => MossBlockPixel(x, y, n, h),
            VoxelCatalog.SliceWillowLeaves => CutoutLeavesPixel(x, y, n, 86, 122, 74),

            VoxelCatalog.SliceAcaciaLogSide => BarkPixel(x, y, n, 122, 114, 106, 84, 78, 72),
            VoxelCatalog.SliceAcaciaLeaves => CutoutLeavesPixel(x, y, n, 128, 146, 68),
            VoxelCatalog.SlicePalmLeaves => PalmLeavesPixel(x, y, n),

            VoxelCatalog.SliceSaltCrust => SaltCrustPixel(x, y, n, h, pink: false),
            VoxelCatalog.SlicePinkSaltBlock => SaltCrustPixel(x, y, n, h, pink: true),

            VoxelCatalog.SliceMyceliumTop => MyceliumTopPixel(x, y, n, h),
            VoxelCatalog.SliceMyceliumSide =>
                y >= 11 + ((int)(Hash(x, 0, 53) & 3) - 1)
                    ? MyceliumTopPixel(x, y, n, h)
                    : DirtPixel(x, y, n),
            VoxelCatalog.SliceMushroomStem => MushroomStemPixel(x, y, n, h),
            VoxelCatalog.SliceGiantRedMushroomCap => GiantRedMushroomCapPixel(x, y, n),
            VoxelCatalog.SliceGiantBrownMushroomCap => GiantBrownMushroomCapPixel(x, y, n, h),

            VoxelCatalog.SliceAmethystBlock => CrystalFacetPixel(x, y, n, 132, 82, 186, 186, 136, 236, 84, 48, 132),
            VoxelCatalog.SliceAmethystCrystal => CrystalFacetPixel(x, y, n, 178, 104, 236, 238, 194, 255, 116, 56, 176),
            VoxelCatalog.SliceCyanCrystal => CrystalFacetPixel(x, y, n, 68, 206, 224, 194, 246, 252, 34, 132, 162),

            VoxelCatalog.SlicePackedIce => IcePixel(x, y, n, 134, 180, 228, 208, 234, 252),
            VoxelCatalog.SliceBlueIce => IcePixel(x, y, n, 92, 152, 228, 174, 218, 252),

            VoxelCatalog.SliceBasalt => BasaltPixel(x, y, n),
            VoxelCatalog.SliceMagmaRock => MagmaRockPixel(x, y, n, h),
            VoxelCatalog.SliceObsidian => ObsidianPixel(x, y, n, h),
            VoxelCatalog.SliceVolcanicAsh => VolcanicAshPixel(x, y, n, h),
            VoxelCatalog.SliceMossyStoneBrick => MossyStoneBrickPixel(x, y, n, h),

            _ => Rgb(255, 0, 255),
        };
    }

    // =========================================================================
    // Harmonious Natural 16x16 Terrain & Liquid Pixel Art
    // =========================================================================

    private static (byte, byte, byte, byte) GrassTopPixel(int x, int y, int n, uint h)
    {
        // Soft natural MC 16x16 grass top grayscale tint-mask (shader multiplies by biome grass color!)
        int tuft = ((x * 3 + y * 5) % 7 == 0) ? 16 : (((h & 7) == 0) ? -18 : (n * 3) / 4);
        int v = Math.Clamp(168 + tuft, 118, 208);
        return Rgb(v, v, v);
    }

    private static (byte, byte, byte, byte) GrassSidePixel(int x, int y, int n, uint h)
    {
        int overhang = 11 + ((int)(Hash(x, 0, 19) & 3) - 1);
        if (y >= overhang)
        {
            // Vibrant green lip pixels -> detected cleanly by shader (tex.g > tex.r * 1.15) for exact biome tint match!
            int g = Math.Clamp(172 + n, 128, 212);
            return Rgb((g * 68) / 100, g, (g * 56) / 100);
        }
        if (y == overhang - 1)
            return Rgb(94, 72, 52); // soft overhang shadow on dirt
        return DirtPixel(x, y, n);
    }

    private static (byte, byte, byte, byte) SandPixel(int x, int y, int n, uint h)
    {
        // Soft wind-rippled golden-cream MC desert sand
        int rippleWave = ((y + ((x >> 2) & 1)) & 3);
        int ripple = rippleWave == 0 ? 11 : (rippleWave == 2 ? -11 : 0);
        if ((h & 15) == 0) return Rgb(188, 166, 118);
        if ((h & 15) == 1) return Rgb(242, 230, 188);
        return Rgb(224 + ripple + (n * 2) / 3, 206 + ripple + n / 2, 154 + ripple / 2 + n / 3);
    }

    private static (byte, byte, byte, byte) SandstoneTopPixel(int x, int y, int n)
    {
        if (x == 0 || y == 0) return Rgb(178, 156, 108);
        if (x == 15 || y == 15) return Rgb(236, 220, 174);
        int grit = ((Hash(x, y, 2203) & 7) == 0) ? -14 : (((Hash(x, y, 2207) & 7) == 0) ? 12 : n / 2);
        return Rgb(218 + grit, 198 + grit, 146 + grit / 2);
    }

    private static (byte, byte, byte, byte) SandstoneSidePixel(int x, int y, int n)
    {
        if (y == 15 || y == 12 || y == 4) return Rgb(172, 148, 102);
        if (y == 14 && (x & 3) == 0) return Rgb(180, 156, 110);
        if (y > 12) return Rgb(230 + n / 2, 212 + n / 2, 162 + n / 2);
        int grit = ((Hash(x, y, 2237) & 7) == 0) ? -14 : n / 2;
        return Rgb(214 + grit, 192 + grit, 138 + grit / 2);
    }

    private static (byte, byte, byte, byte) SnowPixel(int x, int y, int n, uint h)
    {
        int drift = ((x + y * 2) % 6 == 0) ? -14 : (((x - y + 16) % 8 == 0) ? -8 : 0);
        if ((h & 15) == 0) return Rgb(186, 204, 222);
        if ((h & 15) == 1) return Rgb(232, 238, 244);
        return Rgb(216 + drift + n / 3, 224 + drift / 2 + n / 4, 234 + n / 4);
    }

    private static (byte, byte, byte, byte) IcePixel(int x, int y, int n, int br, int bg, int bb, int hr, int hg, int hb)
    {
        bool streak = ((x + y) % 8 == 0 && x >= 2 && x <= 13) || ((x + y) % 8 == 1 && (x == 4 || x == 10));
        if (streak) return Rgb(hr, hg, hb);
        bool deepFacet = ((x - y + 16) % 7 == 0);
        if (deepFacet) return Rgb(br - 20, bg - 14, bb - 6);
        return Rgb(br + (n * 2) / 3, bg + (n * 2) / 3, bb + n / 2);
    }

    private static (byte, byte, byte, byte) DeepSlatePixel(int x, int y, int n)
    {
        if (y % 4 == 0 && ((x + y) & 3) != 0) return Rgb(54, 58, 66);
        if (y % 4 == 1 && ((x + y) & 3) == 1) return Rgb(106, 110, 122);
        return Rgb(80 + n, 84 + n, 94 + n);
    }

    private static (byte, byte, byte, byte) MesaStrataPixel(int x, int y, int n, uint h, int r1, int g1, int b1, int r2, int g2, int b2)
    {
        int band = (y + ((x >> 3) & 1)) & 3;
        if (band == 0) return Rgb(r2 + n / 2, g2 + n / 2, b2 + n / 2);
        if (band == 2) return Rgb(r1 + 16 + n / 2, g1 + 14 + n / 2, b1 + 10 + n / 2);
        if ((h & 11) == 0) return Rgb(r2 - 12, g2 - 8, b2 - 6);
        return Rgb(r1 + (n * 2) / 3, g1 + (n * 2) / 3, b1 + n / 2);
    }

    private static (byte, byte, byte, byte) TerracottaBandPixel(int x, int y, int n)
    {
        if (y == 3 || y == 12) return Rgb(126, 66, 48);
        if (y < 3 || y > 12) return Rgb(164 + n / 2, 86 + n / 2, 60 + n / 2);
        if (y == 7 || y == 8) return Rgb(228 + n / 2, 200 + n / 2, 158 + n / 2);
        return Rgb(202 + n / 2, 158 + n / 2, 114 + n / 2);
    }

    private static (byte, byte, byte, byte) WaterCausticPixel(int x, int y, int n)
    {
        // Soft luminous white-cyan grayscale caustic mask (tinted cleanly by biome water color in shader!)
        int w1 = (x + y * 2) & 7;
        int w2 = (x * 2 - y + 16) & 7;
        if (w1 == 0 || w2 == 0) return Rgba(236, 248, 255, 224);
        if (w1 == 4 && w2 == 4) return Rgba(148, 178, 206, 204);
        return Rgba(188 + n / 2, 214 + n / 2, 234 + n / 2, 210);
    }

    private static (byte, byte, byte, byte) LavaPixel(int x, int y, int n)
    {
        uint h = Hash(x >> 1, y >> 1, 9011);
        if ((h & 7) == 0) return Rgb(255, 240, 128);
        if ((h & 3) == 1) return Rgb(246, 150, 36);
        if ((h & 7) == 6) return Rgb(124, 34, 16);
        return Rgb(224 + n / 2, 84 + n / 2, 22);
    }

    // =========================================================================
    // Extended 20-Biome Harmonious Pixel Art & Interactive Oak Door
    // =========================================================================

    private static (byte, byte, byte, byte) OakDoorPixel(int x, int y, int n)
    {
        // Classic MC Oak Door: sturdy oak frame, 4-pane window lattice on upper half, forged iron handle!
        if (x == 0 || x == 15 || y == 0 || y == 15) return Rgb(106, 78, 44);
        if (x == 1 || x == 14 || y == 1 || y == 14 || y == 7 || y == 8)
            return Rgb(158 + n / 3, 122 + n / 3, 74 + n / 3);
        // Upper half 2x2 lattice window panes (y 9..13, x 3..12)
        if (y >= 9 && y <= 13 && x >= 3 && x <= 12)
        {
            if (x == 7 || x == 8 || y == 11) return Rgb(118, 88, 50); // wood mullion
            return Rgb(192, 224, 238); // glazed skylight glass pane
        }
        // Forged iron door handle on right (x 11..12, y 5..6)
        if (x >= 11 && x <= 12 && y >= 5 && y <= 6) return Rgb(56, 58, 64);
        // Lower recessed wood panel
        if (y >= 2 && y <= 6 && x >= 3 && x <= 10)
        {
            if (x == 3 || x == 10 || y == 2 || y == 6) return Rgb(122, 90, 52);
            return Rgb(172 + n / 3, 136 + n / 3, 86 + n / 3);
        }
        return Rgb(164 + n / 3, 128 + n / 3, 80 + n / 3);
    }

    private static (byte, byte, byte, byte) BarkPixel(int x, int y, int n, int r, int g, int b, int dr, int dg, int db)
    {
        if (x % 4 == 0 || ((x % 4 == 2) && (y % 5 == 0))) return Rgb(dr + n / 2, dg + n / 2, db + n / 2);
        return Rgb(r + n / 2, g + n / 2, b + n / 2);
    }

    private static (byte, byte, byte, byte) CutoutLeavesMaskPixel(int x, int y, int n, uint h, int baseLuma)
    {
        // Grayscale tint-mask cutout leaves so biome foliage colors blend smoothly across Plains/Forest/Taiga!
        bool hole = ((h & 15) <= 2) && !((x == 0 || x == 15) && (y == 0 || y == 15));
        if (hole) return Rgba(0, 0, 0, 0);
        int d = (h & 3) == 0 ? -28 : ((h & 7) == 5 ? 24 : n);
        int v = Math.Clamp(baseLuma + d, 88, 224);
        return Rgb((v * 74) / 100, v, (v * 64) / 100);
    }

    private static (byte, byte, byte, byte) CherryLeavesPixel(int x, int y, int n, uint h)
    {
        if ((h & 15) <= 2 && !((x == 0 || x == 15) && (y == 0 || y == 15))) return Rgba(0, 0, 0, 0);
        if ((h & 7) == 5) return Rgb(248, 220, 232);
        if ((h & 3) == 0) return Rgb(212, 134, 168);
        return Rgb(238 + n / 2, 174 + n / 2, 202 + n / 2);
    }

    private static (byte, byte, byte, byte) CherryPetalGrassPixel(int x, int y, int n, uint h)
    {
        if ((h & 15) == 0 || ((x == 4 && y == 5) || (x == 11 && y == 12) || (x == 9 && y == 3)))
            return Rgb(244, 184, 210);
        if ((h & 15) == 1) return Rgb(228, 148, 182);
        int gDelta = ((x + y) & 1) == 0 ? 8 : -8;
        return Rgb(106 + n + gDelta / 2, 164 + n + gDelta, 88 + n / 2);
    }

    private static (byte, byte, byte, byte) AutumnLeafLitterPixel(int x, int y, int n, uint h)
    {
        uint kind = h & 7;
        if (kind == 0) return Rgb(204, 122, 54);
        if (kind == 1) return Rgb(174, 62, 48);
        if (kind == 2) return Rgb(214, 178, 68);
        return Rgb(144 + n, 114 + n, 68 + n / 2);
    }

    private static (byte, byte, byte, byte) BambooStalkPixel(int x, int y, int n)
    {
        if (y == 0 || y == 8) return Rgb(186, 208, 128);
        if (y == 1 || y == 9) return Rgb(68, 116, 48);
        if (x == 0 || x == 15) return Rgb(72, 124, 52);
        if (x == 4 || x == 5) return Rgb(144, 202, 98);
        return Rgb(98 + n / 2, 164 + n / 2, 68 + n / 2);
    }

    private static (byte, byte, byte, byte) JungleBarkPixel(int x, int y, int n, uint h)
    {
        if ((h & 7) == 0 && (x & 3) != 0) return Rgb(74, 134, 62);
        if (y % 4 == 0) return Rgb(72, 58, 38);
        return Rgb(110 + n / 2, 92 + n / 2, 62 + n / 2);
    }

    private static (byte, byte, byte, byte) SwampMudPixel(int x, int y, int n, uint h)
    {
        if ((h & 15) == 0) return Rgb(56, 72, 50);
        if ((h & 7) == 1) return Rgb(58, 52, 48);
        return Rgb(84 + n, 76 + n, 66 + n / 2);
    }

    private static (byte, byte, byte, byte) MossBlockPixel(int x, int y, int n, uint h)
    {
        if ((h & 7) == 0) return Rgb(118, 158, 76);
        if ((h & 7) == 1) return Rgb(62, 96, 46);
        return Rgb(90 + n, 128 + n, 62 + n / 2);
    }

    private static (byte, byte, byte, byte) PalmLeavesPixel(int x, int y, int n)
    {
        int rib = (x + y) & 3;
        if (rib == 3 && (Hash(x, y, 733) & 1) == 0) return Rgba(0, 0, 0, 0);
        if (rib == 0) return Rgb(110, 178, 82);
        return Rgb(68 + n / 2, 138 + n / 2, 64 + n / 2);
    }

    private static (byte, byte, byte, byte) SaltCrustPixel(int x, int y, int n, uint h, bool pink)
    {
        bool crack = (x == 0 || y == 0 || ((x + y) == 15) || (x == 8 && y < 8) || (y == 8 && x >= 8));
        if (crack)
            return pink ? Rgb(192, 150, 158) : Rgb(184, 196, 208);
        if ((h & 11) == 0) return Rgb(248, 250, 252);
        return pink
            ? Rgb(234 + n / 2, 198 + n / 2, 206 + n / 2)
            : Rgb(228 + n / 2, 234 + n / 2, 240 + n / 2);
    }

    private static (byte, byte, byte, byte) MyceliumTopPixel(int x, int y, int n, uint h)
    {
        if ((h & 11) == 0) return Rgb(176, 158, 186);
        if ((h & 7) == 1) return Rgb(98, 80, 104);
        return Rgb(130 + n, 110 + n, 136 + n);
    }

    private static (byte, byte, byte, byte) MushroomStemPixel(int x, int y, int n, uint h)
    {
        if (x % 4 == 0) return Rgb(192 + n / 2, 184 + n / 2, 168 + n / 2);
        if ((h & 15) == 0) return Rgb(174, 164, 148);
        return Rgb(222 + n / 2, 214 + n / 2, 198 + n / 2);
    }

    private static (byte, byte, byte, byte) GiantRedMushroomCapPixel(int x, int y, int n)
    {
        bool spot = ((x >= 2 && x <= 4 && y >= 2 && y <= 4)
                  || (x >= 10 && x <= 13 && y >= 4 && y <= 6)
                  || (x >= 5 && x <= 8 && y >= 10 && y <= 13)
                  || (x >= 12 && x <= 14 && y >= 11 && y <= 13));
        if (spot) return Rgb(242, 238, 228);
        if (x == 0 || y == 0) return Rgb(148, 42, 40);
        return Rgb(194 + n / 2, 54 + n / 2, 50 + n / 2);
    }

    private static (byte, byte, byte, byte) GiantBrownMushroomCapPixel(int x, int y, int n, uint h)
    {
        if ((h & 7) == 0) return Rgb(184, 146, 108);
        if ((h & 11) == 1) return Rgb(118, 86, 58);
        return Rgb(154 + n, 116 + n, 84 + n / 2);
    }

    private static (byte, byte, byte, byte) CrystalFacetPixel(
        int x, int y, int n,
        int mr, int mg, int mb,
        int hr, int hg, int hb,
        int dr, int dg, int db)
    {
        int diagA = (x + y) & 7;
        int diagB = (x - y + 16) & 7;
        if (diagA == 0 || diagB == 0) return Rgb(hr, hg, hb);
        if (diagA == 1 || diagB == 7) return Rgb(dr + n / 2, dg + n / 2, db + n / 2);
        return Rgb(mr + n, mg + n, mb + n);
    }

    private static (byte, byte, byte, byte) BasaltPixel(int x, int y, int n)
    {
        if (x % 4 == 0) return Rgb(42, 44, 50);
        if (x % 4 == 1) return Rgb(92, 94, 102);
        return Rgb(66 + n, 68 + n, 76 + n);
    }

    private static (byte, byte, byte, byte) MagmaRockPixel(int x, int y, int n, uint h)
    {
        int crack = Math.Abs(((x * 3 + y * 5) & 15) - 7);
        int crack2 = Math.Abs(((x * 5 - y * 3 + 32) & 15) - 7);
        if (crack == 0 || crack2 == 0) return Rgb(255, 224, 96);
        if (crack == 1 || crack2 == 1) return Rgb(238, 114, 32);
        if ((h & 7) == 0) return Rgb(148, 48, 24);
        return Rgb(56 + n / 2, 44 + n / 2, 44 + n / 2);
    }

    private static (byte, byte, byte, byte) ObsidianPixel(int x, int y, int n, uint h)
    {
        if ((h & 11) == 0) return Rgb(88, 56, 128);
        if ((h & 7) == 1) return Rgb(24, 18, 36);
        if ((x + y * 2) % 9 == 0) return Rgb(64, 42, 96);
        return Rgb(42 + n / 2, 32 + n / 2, 58 + n / 2);
    }

    private static (byte, byte, byte, byte) VolcanicAshPixel(int x, int y, int n, uint h)
    {
        int ripple = ((y + (x >> 2)) & 3) == 0 ? 12 : -8;
        if ((h & 11) == 0) return Rgb(76, 74, 80);
        if ((h & 15) == 1) return Rgb(172, 170, 176);
        return Rgb(122 + ripple + n, 120 + ripple + n, 126 + ripple + n);
    }

    private static (byte, byte, byte, byte) MossyStoneBrickPixel(int x, int y, int n, uint h)
    {
        bool mortar = (y == 0 || y == 8 || (y < 8 && x == 0) || (y >= 8 && x == 8));
        bool moss = (mortar && ((h & 3) != 0)) || ((y == 1 || y == 9 || x == 1) && (h & 3) == 0) || ((h & 15) == 0);
        if (moss) return Rgb(78 + n / 2, 128 + n, 64 + n / 2);
        if (mortar) return Rgb(72, 76, 80);
        int blockTone = (int)(Hash(x / 8, y / 8, 5519) & 19) - 10;
        return Rgb(128 + blockTone + n / 2, 132 + blockTone + n / 2, 130 + blockTone + n / 2);
    }

    private static (byte, byte, byte, byte) CutoutLeavesPixel(int x, int y, int n, int br, int bg, int bb)
    {
        uint h = Hash(x, y, 541);
        bool hole = ((h & 15) <= 2) && !((x == 0 || x == 15) && (y == 0 || y == 15));
        if (hole) return Rgba(0, 0, 0, 0);
        int d = (h & 3) == 0 ? -24 : ((h & 7) == 5 ? 22 : n / 2);
        return Rgb(br + d, bg + d, bb + d / 2);
    }

    private static (byte, byte, byte, byte) BrickPixel(int x, int y, int n)
    {
        int row = y / 4;
        int bx = (x + (row & 1) * 4) % 8;
        if (y % 4 == 0 || bx == 0) return Rgb(186, 180, 172);
        int tone = (int)(Hash(row, (x + (row & 1) * 4) / 8, 1201) & 19) - 10;
        return Rgb(156 + tone + n / 3, 84 + tone / 2 + n / 3, 66 + tone / 2 + n / 3);
    }

    private static (byte, byte, byte, byte) BookshelfPixel(int x, int y, int n)
    {
        if (y <= 1 || y >= 14 || y == 7 || y == 8)
            return PlanksPixel(x, y, n, 174, 138, 88, 124, 94, 56);
        if (x == 0 || x == 15) return Rgb(118, 88, 52);

        int shelf = y < 7 ? 0 : 1;
        int bookIdx = (x - 1) / 2;
        bool spineEdge = ((x - 1) % 2) == 0;
        uint bh = Hash(bookIdx, shelf, 1319);
        int topTrim = shelf == 0 ? 6 : 13;
        if (y == topTrim && (bh & 3) == 0) return Rgb(48, 36, 26);

        (int r, int g, int b) = (bh % 6) switch
        {
            0 => (168, 58, 54),
            1 => (58, 102, 162),
            2 => (68, 132, 74),
            3 => (196, 162, 68),
            4 => (136, 76, 142),
            _ => (150, 112, 74),
        };
        if (y == (shelf == 0 ? 4 : 11)) return Rgb(224, 200, 138);
        int shade = spineEdge ? -14 : 10;
        return Rgb(r + shade, g + shade, b + shade);
    }

    private static (byte, byte, byte, byte) CraftingTopPixel(int x, int y, int n)
    {
        if (x == 0 || x == 15 || y == 0 || y == 15) return Rgb(112, 82, 48);
        if (x == 1 || x == 14 || y == 1 || y == 14) return Rgb(162, 126, 78);
        if (x == 5 || x == 10 || y == 5 || y == 10) return Rgb(96, 68, 38);
        return Rgb(184 + n / 3, 146 + n / 3, 96 + n / 3);
    }

    private static (byte, byte, byte, byte) CraftingSidePixel(int x, int y, int n)
    {
        if (y >= 13) return Rgb(122, 88, 50);
        if ((x >= 3 && x <= 5 && y >= 5 && y <= 10) || (x == 6 && y >= 8 && y <= 10))
            return Rgb(182, 188, 196);
        if (x == 11 && y >= 4 && y <= 9) return Rgb(112, 80, 46);
        if (x >= 9 && x <= 13 && y >= 9 && y <= 11) return Rgb(154, 160, 168);
        return PlanksPixel(x, y, n, 172, 136, 86, 122, 92, 54);
    }

    private static (byte, byte, byte, byte) FurnaceFrontPixel(int x, int y, int n, bool lit)
    {
        if (y >= 9 && y <= 12 && x >= 3 && x <= 12) return Rgb(42, 42, 46);
        if (y >= 2 && y <= 6 && x >= 4 && x <= 11 && !(y == 6 && (x == 4 || x == 11)))
        {
            if (!lit) return Rgb(34, 34, 38);
            if (y <= 3) return Rgb(255, 238, 136);
            if (y <= 5) return Rgb(248, 152, 44);
            return Rgb(208, 72, 28);
        }
        return FurnaceSidePixel(x, y, n);
    }

    private static (byte, byte, byte, byte) FurnaceSidePixel(int x, int y, int n)
    {
        if (y == 0 || y == 15 || y == 8) return Rgb(92, 94, 98);
        return StonePixel(x, y, n, 132, 134, 138);
    }

    private static (byte, byte, byte, byte) ChestFrontPixel(int x, int y, int n)
    {
        if (x == 0 || x == 15 || y == 0 || y == 15) return Rgb(76, 54, 30);
        if (y == 10) return Rgb(56, 40, 22);
        if (x >= 7 && x <= 8 && y >= 8 && y <= 11) return Rgb(212, 216, 222);
        return PlanksPixel(x, y, n, 168, 122, 66, 124, 88, 44);
    }

    private static (byte, byte, byte, byte) ChestTopPixel(int x, int y, int n)
    {
        if (x == 0 || x == 15 || y == 0 || y == 15) return Rgb(76, 54, 30);
        if (x == 1 || x == 14 || y == 1 || y == 14) return Rgb(122, 86, 46);
        return PlanksPixel(x, y, n, 172, 126, 68, 128, 92, 48);
    }

    private static (byte, byte, byte, byte) GlassPixel(int x, int y)
    {
        if (x == 0 || x == 15 || y == 0 || y == 15)
            return Rgba(198, 226, 238, 255);
        if ((x == 2 && y == 12) || (x == 3 && y == 13) || (x == 12 && y == 3) || (x == 13 && y == 4))
            return Rgba(238, 248, 255, 255);
        return Rgba(0, 0, 0, 0);
    }

    private static (byte, byte, byte, byte) TallGrassSprite(int x, int y, int n)
    {
        bool blade =
            (x == 2 && y <= 8) || (x == 3 && y >= 5 && y <= 11) ||
            (x == 5 && y <= 10) || (x == 6 && y >= 7 && y <= 13) ||
            (x == 8 && y <= 12) || (x == 9 && y <= 9) ||
            (x == 11 && y <= 11) || (x == 12 && y >= 6 && y <= 13) ||
            (x == 13 && y <= 7) || (y <= 2 && x >= 2 && x <= 13 && ((x & 1) == 0));
        if (!blade) return Rgba(0, 0, 0, 0);
        int tipBoost = y * 4;
        return Rgb(92 + tipBoost / 2 + n / 2, 154 + tipBoost + n / 2, 72 + n / 2);
    }

    private static (byte, byte, byte, byte) FlowerSprite(int x, int y, int pr, int pg, int pb, int sr, int sg, int sb)
    {
        if ((x == 7 || x == 8) && y <= 8) return Rgb(68, 134, 56);
        if ((x == 6 && y == 4) || (x == 9 && y == 5) || (x == 5 && y == 5) || (x == 10 && y == 6))
            return Rgb(84, 154, 66);
        int dx = x - 8;
        int dy = y - 11;
        int d2 = dx * dx + dy * dy;
        if (d2 <= 1) return Rgb(246, 224, 118);
        if (d2 <= 6) return (d2 >= 5) ? Rgb(sr, sg, sb) : Rgb(pr, pg, pb);
        return Rgba(0, 0, 0, 0);
    }

    private static (byte, byte, byte, byte) RedMushroomSprite(int x, int y)
    {
        if ((x == 7 || x == 8) && y <= 5) return Rgb(224, 212, 192);
        if (y >= 5 && y <= 10 && x >= 4 && x <= 11)
        {
            if (y == 10 && (x == 4 || x == 11)) return Rgba(0, 0, 0, 0);
            if ((x == 6 && y == 8) || (x == 9 && y == 7) || (x == 8 && y == 9))
                return Rgb(244, 242, 236);
            return y == 5 ? Rgb(156, 42, 38) : Rgb(202, 54, 48);
        }
        return Rgba(0, 0, 0, 0);
    }

    private static (byte, byte, byte, byte) SugarCaneSprite(int x, int y, int n)
    {
        bool stalk = (x >= 3 && x <= 5) || (x >= 7 && x <= 8) || (x >= 11 && x <= 13);
        if (!stalk) return Rgba(0, 0, 0, 0);
        if (y % 5 == 0) return Rgb(92, 146, 68);
        return Rgb(130 + n / 2, 192 + n / 2, 96 + n / 2);
    }

    private static (byte, byte, byte, byte) LanternSidePixel(int x, int y, int n)
    {
        if (x <= 2 || x >= 13 || y <= 2 || y >= 13 || x == 7 || x == 8)
            return Rgb(50, 54, 62);
        if (y >= 5 && y <= 10) return Rgb(255, 232, 144);
        return Rgb(246 + n / 3, 176 + n / 3, 66);
    }

    private static (byte, byte, byte, byte) TorchEmberPixel(int x, int y)
    {
        if (y >= 11) return Rgb(255, 244, 174);
        if (y >= 7) return Rgb(252, 174, 56);
        return Rgb(124, 90, 52);
    }

    private static (byte, byte, byte, byte) CampfireEmberPixel(int x, int y, int n)
    {
        uint h = Hash(x, y, 1607);
        if ((h & 3) == 0) return Rgb(255, 232, 118);
        if ((h & 3) == 1) return Rgb(246, 122, 36);
        return Rgb(62 + n / 2, 40 + n / 2, 30);
    }

    private static (byte, byte, byte, byte) DirtPixel(int x, int y, int n)
    {
        uint h = Hash(x, y, 211);
        if ((h & 15) == 0) return Rgb(106, 80, 58);
        if ((h & 15) == 1) return Rgb(164, 130, 98);
        return Rgb(138 + n, 106 + (n * 3) / 4, 78 + n / 2);
    }

    private static (byte, byte, byte, byte) StonePixel(int x, int y, int n, int br, int bg, int bb)
    {
        bool seam = ((x * 3 + y * 7) % 15 == 0) || ((Hash(x, y, 317) & 11) == 0);
        bool ridge = ((x * 3 + y * 7) % 15 == 1);
        int delta = seam ? -22 : (ridge ? 16 : (n * 2) / 3);
        return Rgb(br + delta, bg + delta, bb + delta);
    }

    private static (byte, byte, byte, byte) CobblePixel(int x, int y, int n)
    {
        bool mortar = (y % 4 == 0) || ((x + (y / 4) * 3) % 5 == 0);
        if (mortar) return Rgb(78, 80, 84);
        int blockTone = (int)(Hash(x / 3, y / 4, 409) & 25) - 12;
        return Rgb(132 + blockTone + n / 2, 134 + blockTone + n / 2, 138 + blockTone + n / 2);
    }

    private static (byte, byte, byte, byte) LogRingPixel(int x, int y, int n)
    {
        int dx = x - 8;
        int dy = y - 8;
        int dist2 = dx * dx + dy * dy;
        if (dist2 > 46) return Rgb(94 + n / 2, 70 + n / 2, 44 + n / 2);
        bool ring = ((int)MathF.Sqrt(dist2) & 1) == 0;
        return ring
            ? Rgb(158 + n / 2, 126 + n / 2, 82 + n / 2)
            : Rgb(184 + n / 2, 152 + n / 2, 106 + n / 2);
    }

    private static (byte, byte, byte, byte) PlanksPixel(int x, int y, int n, int r, int g, int b, int gr, int gg, int gb)
    {
        bool groove = (y % 4 == 0) || ((x == ((y / 4) * 5 + 3) % 16) && (y % 4 != 0));
        if (groove) return Rgb(gr, gg, gb);
        int board = (int)(Hash(0, y / 4, 613) & 13) - 6;
        return Rgb(r + board + n / 3, g + board + n / 3, b + board + n / 3);
    }

    private static (byte, byte, byte, byte) OrePixel(int x, int y, int n, int or, int og, int ob)
    {
        bool vein = ((Hash(x / 2, y / 2, 811) & 7) == 0) && ((Hash(x, y, 821) & 3) != 0);
        if (vein) return Rgb(or + n / 3, og + n / 3, ob + n / 3);
        return StonePixel(x, y, n, 134, 136, 140);
    }

    private static (byte, byte, byte, byte) GlowstonePixel(int x, int y, int n)
    {
        uint h = Hash(x / 2, y / 2, 919);
        if ((h & 3) == 0) return Rgb(255, 240, 178);
        if ((h & 3) == 1) return Rgb(242, 198, 104);
        return Rgb(204 + n / 2, 154 + n / 2, 74 + n / 2);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (byte, byte, byte, byte) Rgb(int r, int g, int b)
        => ((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (byte, byte, byte, byte) Rgba(int r, int g, int b, int a)
        => ((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), (byte)Math.Clamp(a, 0, 255));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Hash(int x, int y, int seed)
    {
        uint v = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
        v = (v ^ (v >> 13)) * 1274126177u;
        return v ^ (v >> 16);
    }
}
