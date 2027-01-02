// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

namespace XEngine.Runtime;

// Keep only names in the registry so unloading a project releases its package assembly.
internal static class TilemapTypeRedirects
{
    [ModuleInitializer]
    [OnAssemblyLoad(Order = -1000)]
    internal static void Register()
    {
        FromEngine(typeof(Tilemap));
        FromEngine(typeof(TilemapRenderer));
        FromEngine(typeof(TilemapCollider2D));
        FromEngine(typeof(GridBrush));
        FromEngine(typeof(TilePalette));
        FromEngine(typeof(TileBase));
        FromEngine(typeof(Tile));
        FromEngine(typeof(AnimatedTile));
        FromEngine(typeof(GameObjectTile));
        FromEngine(typeof(WeightedRandomTile));
        FromEngine(typeof(RuleTile));
        FromEngine(typeof(RuleTile.Rule));
        FromEngine(typeof(RuleTile.Neighbor));

        FromPackage("TerrainTilemap", typeof(Tilemap));
        FromPackage("TerrainTilemap+Cell", typeof(Tilemap), "+Cell");
        FromPackage("TerrainTilemapRenderer", typeof(TilemapRenderer));
        FromPackage("TerrainTilemapRenderer+Mode", typeof(TilemapRenderer.Mode));
        FromPackage("TerrainTilemapCollider2D", typeof(TilemapCollider2D));
        FromPackage("TerrainTile", typeof(Tile));
        FromPackage("AnimatedTerrainTile", typeof(AnimatedTile));
        FromPackage("PrefabTile", typeof(GameObjectTile));
    }

    private static void FromEngine(Type type) =>
        Redirect(type.FullName!, "XEngine.Runtime", type, "");

    private static void FromPackage(string name, Type type, string suffix = "") =>
        Redirect("XEngine.Tilemaps." + name, "XEngine.2D.Tilemap.Runtime", type, suffix);

    private static void Redirect(string name, string assembly, Type type, string suffix)
    {
        string target = type.FullName + suffix + ", " + type.Assembly.GetName().Name;
        RuntimeTypeRegistry.RegisterAlias(name + ", " + assembly, target);
        RuntimeTypeRegistry.RegisterAlias(name, target);
    }
}
