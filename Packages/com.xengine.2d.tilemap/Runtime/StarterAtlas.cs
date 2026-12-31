// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps;

/// <summary>Procedural 24px starter artwork. The same mask table drives the artwork and the game.</summary>
internal static class StarterAtlas
{
    internal const int Columns = 8, Rows = 18;
    private const int Size = 24;

    internal static Texture2D Create()
    {
        const int width = Size * Columns, height = Size * Rows;
        var pixels = new Color32[width * height];
        int next = 0;
        for (int i = 0; i < 256; i++)
        {
            int tile = TerrainBrush.Offset(TerrainMode.SidesAndCorners, (Neighbours)i);
            // The smallest mask for an offset is the canonical one.
            if (tile != next) continue;
            next++;
            for (int terrain = 0; terrain < 3; terrain++)
            {
                int index = tile + terrain * 47;
                // Imported textures store the bottom scanline first.
                int start = (height - 1 - index / Columns * Size) * width + index % Columns * Size;
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                        pixels[start - y * width + x] = Pixel(terrain, i, x, y);
            }
        }
        // Keep the same sampling path as a regular colour texture imported without hardware sRGB.
        var result = new Texture2D(width, height, false, TextureImageFormat.Color4b) { Srgb = true };
        result.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        result.SetData<Color32>(pixels);
        return result;
    }

    private static Color32 Pixel(int terrain, int mask, int x, int y)
    {
        bool east = x >= Size / 2, south = y >= Size / 2;
        int dx = east ? Size - 1 - x : x, dy = south ? Size - 1 - y : y;
        bool side = (mask & (east ? 2 : 8)) == 0;
        bool cap = (mask & (south ? 4 : 1)) == 0;
        bool inside = (mask & (east ? (south ? 32 : 16) : (south ? 64 : 128))) == 0;
        int d = 10;
        if (side) d = dx;
        if (cap) d = Math.Min(d, dy);
        if (side && cap) d = Math.Min(d, (dx + dy - 4) / 2);
        else if (!side && !cap && inside) d = (int)Math.Sqrt(dx * dx + dy * dy);
        if (d < 0) return default;
        bool dark = south && cap && dy <= dx;
        int color = terrain switch
        {
            0 => d == 0 ? 0x194736 : d == 1 ? (dark ? 0x29714b : 0xb5ec78) :
                d == 2 ? 0x58ac54 : d == 3 && dark ? 0x358254 :
                (x, y) is (4, 12) or (5, 13) or (6, 11) or (17, 4) or (18, 5) ? 0xa2da62 :
                (x, y) is (10, 20) or (11, 20) or (15, 15) ? 0x4da35d : 0x70c65b,
            1 => d == 0 ? 0x935739 : d == 1 ? (dark ? 0xc98a48 : 0xffefae) :
                d == 2 && dark ? 0xdd9d57 :
                (x, y) is (6, 8) or (14, 16) or (15, 16) ? 0xe2a256 : 0xf5c675,
            _ => d == 0 ? 0x155881 : d == 1 ? 0xbef3ed : d == 2 ? 0x50ccd3 :
                d <= 4 ? 0x229dbf : (x, y) is (>= 5 and <= 8, 7) or (>= 14 and <= 18, 16)
                ? 0x3bb6d6 : 0x2385bc
        };
        return new Color32((byte)(color >> 16), (byte)(color >> 8), (byte)color, 255);
    }
}
