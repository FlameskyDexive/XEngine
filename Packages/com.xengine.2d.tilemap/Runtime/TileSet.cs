// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Vector;
using XEngine.Runtime.Resources;
using XEngine.Runtime;

namespace XEngine.Tilemaps;

/// <summary>Opt-in light occlusion independent of movement, contacts and sorting.</summary>
public enum TileOcclusion { None, FullCell, FromCollision, CustomPolygon }

/// <summary>Shared data for a zero-based, row-major atlas tile.</summary>
[Serializable]
public sealed class TileData
{
    /// <summary>Atlas index, counting from the top left.</summary>
    public int Index;
    /// <summary>Optional Tile asset. A sprite on this tile overrides the atlas image.</summary>
    public AssetRef<TileBase> Tile;
    /// <summary>Offset of the sorting point from the bottom edge, in cell heights.</summary>
    public float YSortOrigin;
    /// <summary>Extra height above the cell, in cell heights. Does not affect physics.</summary>
    public float ExtraHeight;
    /// <summary>Gameplay label such as a footstep surface or interaction type.</summary>
    public string Tag = string.Empty;
    /// <summary>Optional footstep sound for movement scripts on this surface.</summary>
    public AssetRef<AudioClip> Footstep;
    /// <summary>Movement cost for gameplay queries. Zero denotes impassable terrain.</summary>
    public float MoveCost = 1f;
    /// <summary>Damage on contact, interpreted by game code.</summary>
    public float Damage;
    /// <summary>Outline used by TilemapShadowCaster2D, off for existing tiles.</summary>
    public TileOcclusion Occlusion;
    /// <summary>Independent polygon in normalized bottom-left cell space.</summary>
    [ShowIf(nameof(Occlusion), TileOcclusion.CustomPolygon)]
    public Float2[]? OcclusionPoints;
}

/// <summary>Reusable atlas, terrain brushes, tile metadata and default collision for multiple layers.</summary>
[CreateAssetMenu("2D/TileSet", Extension = ".asset", Order = 59)]
public sealed class TileSet : ScriptableObject
{
    /// <summary>Optional atlas. Leave empty to use the starter tiles.</summary>
    [HideInInspector] public AssetRef<Texture2D> Atlas;
    /// <summary>Number of columns in Atlas.</summary>
    [HideInInspector] public int Columns = 8;
    /// <summary>Number of rows in Atlas.</summary>
    [HideInInspector] public int Rows = 18;
    /// <summary>Optional palette mapping. Cells, terrain rules, collision and costs all use logical IDs.</summary>
    [HideInInspector] public TileAtlasLayout? AtlasLayout;
    /// <summary>Connection rules keyed by stable terrain IDs.</summary>
    public List<TerrainBrush> Brushes = TerrainBrush.Starter();
    /// <summary>Optional per-tile settings. The first entry for each index wins.</summary>
    public List<TileData> Tiles = [];
    /// <summary>Defaults overridden by matching TilemapCollider2D rules.</summary>
    public List<TileCollisionRule> CollisionRules = [];

    [NonSerialized] private Dictionary<int, TileData>? _lookup;
    [NonSerialized] private float _minimumCost;

    internal float MinimumCost
    {
        get
        {
            EnsureLookup();
            return _minimumCost;
        }
    }

    private void EnsureLookup()
    {
        if (_lookup != null) return;
        _lookup = new(Tiles.Count);
        _minimumCost = 1f;
        for (int i = 0; i < Tiles.Count; i++)
            if (Tiles[i] is { Index: >= 0 } item && _lookup.TryAdd(item.Index, item) &&
                item.MoveCost > 0 && item.MoveCost < _minimumCost)
                _minimumCost = item.MoveCost;
    }
    [field: NonSerialized] internal uint Version { get; private set; }

    /// <summary>Return metadata for an atlas tile, or null for an unconfigured tile.</summary>
    public TileData? GetTileData(int index)
    {
        if (index < 0) return null;
        EnsureLookup();
        return _lookup!.GetValueOrDefault(index);
    }

    internal int IndexOf(TileBase tile)
    {
        for (int i = 0; i < Tiles.Count; i++)
            if (Tiles[i] is { Index: >= 0 } data &&
                (ReferenceEquals(data.Tile.ResWeak, tile) || (tile.AssetID != Guid.Empty && data.Tile.AssetID == tile.AssetID)) &&
                ReferenceEquals(GetTileData(data.Index), data))
                return data.Index;
        return -1;
    }

    /// <summary>Invalidate all referencing layers after a batch of programmatic edits.</summary>
    public void Refresh()
    {
        _lookup = null;
        Version++;
    }

    /// <inheritdoc/>
    public override void OnValidate()
    {
        Columns = Math.Max(1, Columns);
        Rows = Math.Max(1, Rows);
        Refresh();
    }
}
