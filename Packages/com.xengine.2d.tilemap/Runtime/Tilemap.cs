// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

/// <summary>One sparse layer for painted terrain, atlas indices and TileBase assets.</summary>
[AddComponentMenu("2D/Tilemap")]
[ComponentIcon("\uf00a")]
public sealed partial class Tilemap : GridLayer2D
{
    /// <summary>Side length of a render and collision chunk in cells.</summary>
    public const int ChunkSize = 32;

    /// <summary>Playback multiplier for all animated tiles on this layer. Zero pauses the clock.</summary>
    public float AnimationFrameRate = 1f;

    [NonSerialized] private double _animationTime;
    [NonSerialized] private float _lastSample;

    /// <summary>Layer clock in seconds, shared by scene views and the Tile Palette.</summary>
    public double AnimationTime
    {
        get
        {
            float now = Time.TimeSinceStartup;
            if (now < _lastSample) _animationTime = 0;
            else if (float.IsFinite(AnimationFrameRate) && AnimationFrameRate > 0)
                _animationTime += (double)(now - _lastSample) * AnimationFrameRate;
            _lastSample = now;
            return _animationTime;
        }
    }

    /// <summary>Shared definitions. Unassigned maps retain their embedded palette.</summary>
    public AssetRef<TileSet> TileSet;
    /// <summary>Active image for the painter, including shared palettes.</summary>
    public AssetRef<Texture2D> ActiveAtlas => TileSet.Res is { } set ? set.Atlas : Atlas;
    /// <summary>Active brushes, either shared or local.</summary>
    public List<TerrainBrush> ActiveBrushes => TileSet.Res?.Brushes ?? Brushes;

    /// <summary>Zero-based, row-major atlas from top left. Empty uses the built-in pixel tiles.</summary>
    public AssetRef<Texture2D> Atlas;
    /// <summary>Columns in the custom atlas.</summary>
    public int Columns = 8;
    /// <summary>Rows in the custom atlas.</summary>
    public int Rows = 18;
    /// <summary>Optional palette mapping. Cells, terrain rules, collision and costs all use logical IDs.</summary>
    [HideInInspector] public TileAtlasLayout? AtlasLayout;
    /// <summary>Stable IDs and optional rule overrides. Call Refresh after editing via script.</summary>
    public List<TerrainBrush> Brushes = TerrainBrush.Starter();
    /// <summary>2D render layer ID.</summary>
    [HideInInspector] public int SortingLayer;
    /// <summary>In-layer draw order.</summary>
    [HideInInspector] public int SortingOrder;

    // Keep the integer stroke format (including undo and saved terrain IDs).
    // The upper half of inverted indices is reserved for direct TileBase references.
    private const int AssetStart = 1 << 30;
    [SerializeField, HideInInspector] private List<AssetRef<TileBase>> tileAssets = [];
    [NonSerialized] private readonly Dictionary<int, Tile> _atlasTiles = [];

    internal static bool IsAssetCell(int value) => value <= ~AssetStart;

    /// <inheritdoc/>
    public override void OnAddedToScene()
    {
        // Scripts and physics can query cells in OnEnable, before a frame has
        // streamed. Load the definitions once per palette, never per cell.
        // Sprite images and atlas textures continue to stream independently.
        _lastSample = Time.TimeSinceStartup;
        _animationTime = 0;
        LoadTileDefinitions();
    }

    private void LoadTileDefinitions()
    {
        _maySpawn = false;
        TileSet.EnsureLoaded();
        if (TileSet.ResWeak is { } set)
            foreach (var data in set.Tiles)
                if (data != null && !data.Tile.IsExplicitNull)
                {
                    data.Tile.EnsureLoaded();
                    _maySpawn |= CanSpawn(data.Tile.ResWeak);
                }

        for (int i = 0; i < tileAssets.Count; i++)
        {
            var entry = tileAssets[i];
            entry.EnsureLoaded();
            _maySpawn |= CanSpawn(entry.ResWeak);
            tileAssets[i] = entry;
        }
    }

    /// <summary>Optional aligned wall layer. Any occupied cell blocks walking on this layer.</summary>
    public Tilemap? ObstacleTilemap;

    // Track occupancy independently of traversal costs. Cross-linked layers never recurse.
    [NonSerialized] private uint _occupancyVersion, _wallVersion;
    [NonSerialized] private Int2? _lastOccupancyChange;
    [NonSerialized] private Tilemap? _walls;
    private Tilemap? Walls => ObstacleTilemap is { IsDisposed: false, EnabledInHierarchy: true } layer &&
        !ReferenceEquals(layer, this) ? layer : null;

    [NonSerialized] private TileSet? _costSet;
    [NonSerialized] private uint _costVersion;

    /// <inheritdoc/>
    public override float GetMoveCost(int x, int y)
    {
        if (!HasTile(x, y) || Walls?.HasTile(x, y) == true) return 0;
        float cost = GetTileData(x, y)?.MoveCost ?? 1f;
        return float.IsFinite(cost) && cost > 0 ? cost : 0;
    }

    /// <inheritdoc/>
    public override float MinimumMoveCost => TileSet.Res?.MinimumCost ?? 1f;

    /// <inheritdoc/>
    public override uint GridVersion
    {
        get
        {
            var set = TileSet.Res;
            uint version = set?.Version ?? 0;
            if (!ReferenceEquals(_costSet, set) || _costVersion != version)
            {
                _costSet = set;
                _costVersion = version;
                MarkGridChanged();
            }
            var walls = Walls;
            uint occupancy = walls?._occupancyVersion ?? 0;
            if (!ReferenceEquals(_walls, walls) || _wallVersion != occupancy)
            {
                if (ReferenceEquals(_walls, walls) && unchecked(_wallVersion + 1) == occupancy &&
                    walls?._lastOccupancyChange is { } cell)
                    NotifyNavigationChanged(cell, cell);
                else MarkGridChanged();
                _wallVersion = occupancy;
                _walls = walls;
            }
            return base.GridVersion;
        }
    }

    /// <summary>Number of occupied sparse chunks.</summary>
    public int ChunkCount { get { EnsureIndex(); return _chunks.Count; } }

    /// <summary>Whether a cell contains any kind of tile.</summary>
    public bool HasTile(int x, int y) => GetCell(x, y) != 0;

    /// <summary>Look up a tile asset or the atlas tile resolved by the terrain rules.</summary>
    public TileBase? GetTile(int x, int y)
    {
        int value = GetCell(x, y);
        if (value == 0) return null;
        if (IsAssetCell(value)) return DirectTile(value);
        int index = GetTileIndex(x, y);
        if (index < 0) return null;
        if (TileSet.Res?.GetTileData(index) is { } data && !data.Tile.IsExplicitNull) return data.Tile.Res;
        if (!_atlasTiles.TryGetValue(index, out Tile? generated))
            _atlasTiles.Add(index, generated = new Tile { AtlasIndex = index });
        return generated;
    }

    /// <summary>Return an explicitly painted asset, without generating a fallback atlas Tile.</summary>
    public TileBase? GetTileAsset(int x, int y)
    {
        int value = GetCell(x, y);
        return value == 0 ? null : IsAssetCell(value) ? DirectTile(value) : GetTileData(x, y)?.Tile.Res;
    }

    // Rendering, animation queries and prefab creation use the same rule result.
    // Bound chained output resolution in case a rule refers back to itself.
    private TileBase? ResolveAsset(int x, int y, TileBase? asset)
    {
        for (int i = 0; i < 8; i++)
        {
            if (asset is RuleTile rule) asset = rule.Resolve(this, x, y);
            else if (asset is WeightedRandomTile random) asset = random.Pick(0, x, y);
            else return asset;
        }
        return null;
    }

    private TileBase? CellAsset(int x, int y) => ResolveAsset(x, y, GetTileAsset(x, y));

    /// <summary>Number of animation frames at a cell, or zero for a static tile.</summary>
    public int GetAnimationFrameCount(int x, int y) => CellAsset(x, y) switch
    {
        AnimatedTile animation => animation.FrameCount,
        _ => 0
    };

    /// <summary>Current zero-based frame at a cell.</summary>
    public int GetAnimationFrame(int x, int y) => CellAsset(x, y) switch
    {
        AnimatedTile animation => animation.GetFrameIndex(AnimationTime, x, y),
        _ => 0
    };

    /// <summary>Current sprite override, or null for an empty or atlas-only cell.</summary>
    public Sprite? GetSprite(int x, int y)
    {
        TileBase? asset = CellAsset(x, y);
        if (asset is AnimatedTile animation && animation.FrameCount != 0)
        {
            int frame = animation.GetFrameIndex(AnimationTime, x, y);
            if (animation.AnimatedSprites.Count != 0) return animation.AnimatedSprites[frame].Res;
            asset = ResolveAsset(x, y, animation.Frames[frame]);
        }
        return asset switch
        {
            Tile tile => tile.Sprite.Res,
            GameObjectTile tile => tile.Sprite.Res,
            _ => null
        };
    }

    /// <summary>Typed variant of GetTile.</summary>
    public T? GetTile<T>(int x, int y) where T : TileBase => GetTile(x, y) as T;

    private TileBase? DirectTile(int value)
    {
        int slot = ~value - AssetStart;
        return (uint)slot < (uint)tileAssets.Count ? tileAssets[slot].Res : null;
    }

    /// <summary>Place a TileBase, or pass null to erase the cell.</summary>
    public void SetTile(int x, int y, TileBase? tile)
    {
        SetCell(x, y, GetTileValue(tile));
    }

    /// <summary>Register a tile for line, fill and stroke operations. The returned value is local to this layer.</summary>
    public int GetTileValue(TileBase? tile)
    {
        if (tile is null) return 0;
        int index = TileSet.Res?.IndexOf(tile) ?? -1;
        if (index < 0 && tile is Tile { AtlasIndex: >= 0 } atlas &&
            _atlasTiles.TryGetValue(atlas.AtlasIndex, out Tile? generated) && ReferenceEquals(generated, tile))
            index = atlas.AtlasIndex;
        if (index >= 0 && index < AssetStart) return ~index;
        int slot = 0;
        for (; slot < tileAssets.Count; slot++)
            if (ReferenceEquals(tileAssets[slot].ResWeak, tile) ||
                (tile.AssetID != Guid.Empty && tileAssets[slot].AssetID == tile.AssetID)) break;
        if (slot == tileAssets.Count) tileAssets.Add(new AssetRef<TileBase>(tile));
        return ~(AssetStart + slot);
    }

    /// <summary>Get shared data for a fixed or terrain-resolved tile.</summary>
    public TileData? GetTileData(int x, int y) => TileSet.Res?.GetTileData(GetTileIndex(x, y));

    /// <summary>Erase all tiles, keeping the palette available for future strokes.</summary>
    public void ClearAllTiles() => Clear();

    /// <summary>Re-evaluate all visuals and collider rules after editing definitions.</summary>
    public void RefreshAllTiles() => Refresh();

    [Serializable]
    private struct Cell
    {
        public int X;
        public int Y;
        public int Value;
    }

    [SerializeField, HideInInspector] private List<Cell> cells = [];
    [NonSerialized] private readonly Dictionary<(int, int), int> _index = [];
    [NonSerialized] private readonly Dictionary<(int, int), Chunk> _chunks = [];
    [NonSerialized] private List<Cell>? _indexed;

    /// <summary>Number of non-empty cells across all chunks.</summary>
    public int CellCount => cells.Count;

    /// <summary>Changes to logical cells, reported as X, Y, old value, new value. Repainting is silent.</summary>
    [field: NonSerialized] public event Action<int, int, int, int>? CellChanged;

    // Undo can replace the serialized list without sending individual cell changes.
    internal object CellStorage => cells;
    [field: NonSerialized] internal uint BrushVersion { get; private set; }

    // Sequential access for initial collision baking, independent of the renderer's index.
    internal (int X, int Y, int Value) CellAt(int index)
    {
        Cell cell = cells[index];
        return (cell.X, cell.Y, cell.Value);
    }

    private static (int, int) Key(int x, int y) =>
        (x >> 5, y >> 5); // 32x32, including negative coordinates.

    private void EnsureIndex()
    {
        if (ReferenceEquals(_indexed, cells)) return;
        ReleaseChunks();
        _index.Clear();
        for (int i = 0; i < cells.Count; i++)
            Index(i, cells[i]);
        _indexed = cells;
    }

    private void Index(int i, Cell cell)
    {
        var key = Key(cell.X, cell.Y);
        if (!_chunks.TryGetValue(key, out Chunk? chunk))
            _chunks.Add(key, chunk = new Chunk());
        chunk.Points.Add((cell.X, cell.Y));
        _index[(cell.X, cell.Y)] = i;
    }

    /// <summary>Opaque stroke value. Zero is empty, positive is a terrain ID, negative denotes a fixed tile or asset.</summary>
    public int GetCell(int x, int y)
    {
        EnsureIndex();
        return _index.TryGetValue((x, y), out int i) ? cells[i].Value : 0;
    }

    /// <summary>Paint a terrain ID or restore a value from GetCell. Zero erases.</summary>
    public bool SetCell(int x, int y, int value)
    {
        EnsureIndex();
        var point = (x, y);
        int before = 0;
        if (_index.TryGetValue(point, out int i))
        {
            before = cells[i].Value;
            if (before == value) return false;
            if (value == 0)
            {
                int last = cells.Count - 1;
                if (last != i)
                {
                    Cell moved = cells[last];
                    cells[i] = moved;
                    _index[(moved.X, moved.Y)] = i;
                }
                _index.Remove(point);
                cells.RemoveAt(last);
                var key = Key(x, y);
                Chunk chunk = _chunks[key];
                chunk.Points.Remove(point);
                if (chunk.Points.Count == 0)
                {
                    chunk.Dispose();
                    _chunks.Remove(key);
                }
            }
            else cells[i] = new Cell { X = x, Y = y, Value = value };
        }
        else
        {
            if (value == 0) return false;
            var cell = new Cell { X = x, Y = y, Value = value };
            Index(cells.Count, cell);
            cells.Add(cell);
        }

        // Only chunks intersecting the 3x3 neighbourhood can have changed.
        var min = Key(Math.Max(x, int.MinValue + 1) - 1, Math.Max(y, int.MinValue + 1) - 1);
        var max = Key(Math.Min(x, int.MaxValue - 1) + 1, Math.Min(y, int.MaxValue - 1) + 1);
        for (int cy = min.Item2; cy <= max.Item2; cy++)
            for (int cx = min.Item1; cx <= max.Item1; cx++)
                if (_chunks.TryGetValue((cx, cy), out Chunk? dirty))
                {
                    dirty.Dirty = true;
                    dirty.ShadowsDirty = true;
                }
        // Terrain can also change a neighbour's tile selection. Its other side
        // can be owned by a chunk outside the usual 3x3 dirty region.
        if (_shadowSource is not null && (before > 0 || value > 0))
        {
            var first = Key(Math.Max(x, int.MinValue + 2) - 2, Math.Max(y, int.MinValue + 2) - 2);
            var last = Key(Math.Min(x, int.MaxValue - 2) + 2, Math.Min(y, int.MaxValue - 2) + 2);
            for (int cy = first.Item2; cy <= last.Item2; cy++)
                for (int cx = first.Item1; cx <= last.Item1; cx++)
                    if (_chunks.TryGetValue((cx, cy), out var adjacent)) adjacent.ShadowsDirty = true;
        }
        if ((before == 0) != (value == 0))
        {
            _occupancyVersion++;
            _lastOccupancyChange = new(x, y);
        }
        NotifyNavigationChanged(new Int2(Math.Max(x, int.MinValue + 1) - 1, Math.Max(y, int.MinValue + 1) - 1),
            new Int2(Math.Min(x, int.MaxValue - 1) + 1, Math.Min(y, int.MaxValue - 1) + 1));
        if (_objectsEnabled) UpdateObjects(x, y, value);
        CellChanged?.Invoke(x, y, before, value);
        return true;
    }

    /// <summary>Place an exact atlas tile, independent of neighbour changes.</summary>
    public bool SetTile(int x, int y, int tile)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tile);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tile, AssetStart);
        return SetCell(x, y, ~tile);
    }

    /// <summary>Read the resolved atlas index, or -1 for empty or unassigned terrain.</summary>
    public int GetTileIndex(int x, int y) => GetTileIndex(x, y, null);

    /// <summary>Resolve a prospective edit and its neighbours without changing cells, meshes or undo state.</summary>
    public int GetTileIndex(int x, int y, IReadOnlyDictionary<(int, int), int>? edits)
    {
        int value = ReadCell(x, y, edits);
        if (IsAssetCell(value)) return DirectTile(value) is Tile direct ? direct.AtlasIndex : -1;
        if (value <= 0) return ~value;
        var brushes = ActiveBrushes;
        for (int i = 0; i < brushes.Count; i++)
            if (brushes[i]?.Id == value) return brushes[i].Resolve(this, x, y, edits);
        return -1;
    }

    /// <summary>Raw edge and diagonal matches to an ID. Zero matches empty cells.</summary>
    public Neighbours Connections(int x, int y, int id) => ReadNeighbours(x, y, null).Connections(id);

    private int ReadCell(int x, int y, IReadOnlyDictionary<(int, int), int>? edits) =>
        edits != null && edits.TryGetValue((x, y), out int value) ? value : GetCell(x, y);

    internal TerrainNeighbours ReadNeighbours(int x, int y, IReadOnlyDictionary<(int, int), int>? edits) => new()
    {
        North = ReadCell(x, y + 1, edits),
        East = ReadCell(x + 1, y, edits),
        South = ReadCell(x, y - 1, edits),
        West = ReadCell(x - 1, y, edits),
        NorthEast = ReadCell(x + 1, y + 1, edits),
        SouthEast = ReadCell(x + 1, y - 1, edits),
        SouthWest = ReadCell(x - 1, y - 1, edits),
        NorthWest = ReadCell(x - 1, y + 1, edits)
    };

    /// <summary>Fill an inclusive rectangle in either drag direction.</summary>
    public void FillRect(int x0, int y0, int x1, int y1, int value)
    {
        int left = Math.Min(x0, x1);
        int right = Math.Max(x0, x1);
        int top = Math.Max(y0, y1);
        for (long y = Math.Min(y0, y1); y <= top; y++)
            for (long x = left; x <= right; x++) SetCell((int)x, (int)y, value);
    }

    /// <summary>Draw a four-connected stroke so even a diagonal drag forms a continuous path.</summary>
    public void PaintLine(int x, int y, int endX, int endY, int value)
    {
        long dx = Math.Abs((long)endX - x), dy = Math.Abs((long)endY - y);
        long error = dx - dy;
        SetCell(x, y, value);
        while (x != endX || y != endY)
        {
            if (error > 0) { x += endX.CompareTo(x); error -= 2 * dy; }
            else { y += endY.CompareTo(y); error += 2 * dx; }
            SetCell(x, y, value);
        }
    }

    /// <summary>Replace a four-connected region. An open or oversized region leaves the layer unchanged.</summary>
    public bool FloodFill(int x, int y, int value, int limit = 65536)
    {
        int original = GetCell(x, y);
        if (original == value || limit < 1) return false;
        var seen = new HashSet<(int, int)> { (x, y) };
        var queue = new Queue<(int, int)>();
        queue.Enqueue((x, y));
        while (queue.TryDequeue(out var p))
        {
            (int cx, int cy) = p;
            Visit(cx - 1, cy);
            Visit(cx + 1, cy);
            Visit(cx, cy - 1);
            Visit(cx, cy + 1);
            if (seen.Count > limit) return false;
        }
        foreach (var point in seen) SetCell(point.Item1, point.Item2, value);
        return true;

        void Visit(int px, int py)
        {
            if (GetCell(px, py) == original && seen.Add((px, py))) queue.Enqueue((px, py));
        }
    }

    /// <summary>Clear painted cells while keeping the palette and sorting settings.</summary>
    public void Clear()
    {
        if (CellChanged != null)
        {
            while (cells.Count > 0) SetCell(cells[^1].X, cells[^1].Y, 0);
            return;
        }
        cells.Clear();
        _occupancyVersion++;
        _lastOccupancyChange = null;
        MarkGridChanged();
        _index.Clear();
        ReleaseChunks();
        ClearInstances();
    }

    /// <summary>Re-evaluate all chunks after modifying the brush list in code.</summary>
    public void Refresh()
    {
        MarkGridChanged();
        BrushVersion++;
        MarkRenderChunksDirty();
    }

    private void MarkRenderChunksDirty()
    {
        foreach (var chunk in _chunks.Values) chunk.Dirty = true;
    }

    /// <inheritdoc/>
    public override void OnValidate()
    {
        _indexed = null;
        _occupancyVersion++;
        _lastOccupancyChange = null;
        MarkGridChanged();
        BrushVersion++;
    }

    /// <inheritdoc/>
    public override void OnDispose()
    {
        _objectsEnabled = false;
        ClearInstances();
        ReleaseChunks();
        foreach (Tile tile in _atlasTiles.Values) tile.Dispose();
        _atlasTiles.Clear();
        if (_starter is { IsDisposed: false }) _starter.Dispose();
        _starter = null;
        base.OnDispose();
    }

    private void ReleaseChunks()
    {
        foreach (var chunk in _chunks.Values) chunk.Dispose();
        _chunks.Clear();
    }
}
