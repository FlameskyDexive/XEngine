// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

using Box2D.NET;

using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

/// <summary>Combines solid cells into convex shapes on one collider, independently per 32×32 chunk.</summary>
[AddComponentMenu("2D/Tilemap Collider 2D")]
[ComponentIcon("\uf1b2")]
[RequireComponent(typeof(Tilemap))]
public partial class TilemapCollider2D : Collider2D
{
    /// <summary>Positive terrain IDs that do not collide, regardless of their edge sprites.</summary>
    [HideInInspector] public List<int> PassableTerrainIds = [];
    /// <summary>Zero-based atlas indices to ignore when placed as fixed tiles.</summary>
    public List<int> PassableTiles = [];

    private readonly record struct Part(int Start, int Count, B2ShapeId Shape, bool OneWay);

    // Box2D polygons contain inline vertices and normals. Cache the hull relative to
    // a tile origin and translate a value copy for each placement of the same part.
    private sealed class ConvexPart(List<Float2> vertices, Contact contact)
    {
        internal readonly List<Float2> Vertices = vertices;
        internal readonly Contact Contact = contact;
        private Float2 _dx, _dy;
        private B2Polygon _polygon;

        internal B2Polygon Project(Float2 origin, Float2 dx, Float2 dy)
        {
            if (_dx != dx || _dy != dy)
            {
                _dx = dx;
                _dy = dy;
                Span<B2Vec2> points = stackalloc B2Vec2[TilePolygonDecomposer.MaxConvexVertices];
                for (int i = 0; i < Vertices.Count; i++)
                {
                    Float2 p = dx * Vertices[i].X + dy * Vertices[i].Y;
                    points[i] = new B2Vec2(p.X, p.Y);
                }
                var hull = B2Hulls.b2ComputeHull(points, Vertices.Count);
                // Hull construction may discard shallow corners along an internal
                // seam. Prefer the complete convex outline when Box2D accepts it,
                // so the neighbouring piece still shares the very same endpoints.
                if (hull.count >= 3 && hull.count < Vertices.Count)
                {
                    B2Hull exact = default;
                    exact.count = Vertices.Count;
                    bool mirror = dx.X * dy.Y < dx.Y * dy.X;
                    for (int i = 0; i < exact.count; i++)
                        exact.points[i] = points[mirror ? exact.count - i - 1 : i];
                    if (B2Hulls.b2ValidateHull(in exact)) hull = exact;
                }
                _polygon = hull.count < 3 ? default : B2Geometries.b2MakePolygon(in hull, 0f);
            }
            var copy = _polygon;
            var offset = new B2Vec2(origin.X, origin.Y);
            for (int i = 0; i < copy.count; i++) copy.vertices[i] += offset;
            copy.centroid += offset;
            return copy;
        }
    }

    // Keep independent handles so a one-cell edit doesn't destroy untouched contacts.
    // The first tile in a compatible run also owns its full-width rails.
    private readonly record struct TileGeometry(List<ConvexPart> Parts, B2ShapeId[] Shapes, Float2 Origin, Float2 Dx, Float2 Dy)
    {
        internal Float2 Project(Float2 p) => Origin + Dx * p.X + Dy * p.Y;
    }

    private sealed class PolygonTiles
    {
        internal readonly Dictionary<int, TileGeometry> Cells = [];
        internal readonly uint[] Dirty = new uint[32];
        internal bool Rebuild;
        internal B2ShapeId[]? Spare;
    }

    private sealed class Chunk
    {
        // Only mergeable cells occupy Rows. Non-rectangular tiles have a positive style.
        internal readonly uint[] Rows = new uint[32];
        internal readonly List<Part> Parts = [];
        internal readonly List<Float2> Vertices = [];
        internal PolygonTiles? Polygons;
        internal bool RectanglesDirty;
        // Only mixed chunks need a per-cell surface index.
        internal int[]? Styles;
        internal int StyledCount;
        internal bool Pending;

        internal void InvalidateGeometry()
        {
            RectanglesDirty = true;
            if (Polygons == null) return;
            Polygons.Rebuild = true;
            foreach (int index in Polygons.Cells.Keys)
                Polygons.Dirty[index >> 5] |= 1u << (index & 31);
        }

        internal void SetStyle(int index, int style)
        {
            Styles ??= new int[32 * 32];
            if (Styles[index] > 0) StyledCount--;
            Styles[index] = Math.Max(0, style);
            if (style > 0) StyledCount++;
        }
    }

    [NonSerialized] private readonly Dictionary<(int, int), Chunk> _chunks = [];
    [NonSerialized] private readonly List<(int, int)> _dirty = [];
    [NonSerialized] private Chunk? _spare;
    // A pending atlas row is one 32-bit mask, including neighbours across block boundaries.
    [NonSerialized] private readonly Dictionary<(int Block, int Y), uint> _resolve = [];
    [NonSerialized] private readonly HashSet<int> _platforms = [];
    [NonSerialized] private readonly List<Grid> _grids = new(1);
    [NonSerialized] private Tilemap? _map;
    [NonSerialized] private object? _cellStorage;
    [NonSerialized] private List<int>? _terrains, _tiles;
    [NonSerialized] private Float2 _offset;
    [NonSerialized] private Float3 _cellSize, _scale;
    [NonSerialized] private GridLayout _layout;
    [NonSerialized] private bool _rebuild = true;
    [NonSerialized] private B2BodyId _body;
    [NonSerialized] private PlatformFilter? _filter;
    [NonSerialized] private B2ShapeDef _definition;

    /// <summary>Number of live Box2D shapes, after merging.</summary>
    [field: NonSerialized] public int ShapeCount { get; private set; }
    /// <summary>Number of chunks with solid geometry, including edit-mode preview geometry.</summary>
    public int ChunkCount => _chunks.Count;

    /// <summary>Number of chunks sharing this collider.</summary>
    public int ChunkColliderCount => ChunkCount;

    /// <summary>Apply pending edits and merge adjacent shapes.</summary>
    public void RebuildDirtyChunks() => ProcessTilemapChanges();

    /// <summary>Returns the common host of an occupied chunk, or null if the chunk is empty.</summary>
    [Obsolete("All chunks now share the Tilemap GameObject. Use ChunkCount or ShapeCount for diagnostics.")]
    public GameObject? GetChunkHost(int chunkX, int chunkY) => _chunks.ContainsKey((chunkX, chunkY)) ? GameObject : null;

    /// <summary>Number of merged rectangles in a chunk, excluding polygon and slope shapes.</summary>
    public int GetChunkBoxCount(int chunkX, int chunkY) =>
        _chunks.TryGetValue((chunkX, chunkY), out var chunk) ? chunk.Parts.Count : 0;

    private void Changed(int x, int y, int before, int after)
    {
        if (_rebuild) return;
        if (_atlas.Count != 0 && (before > 0 || after > 0))
        {
            // An auto-tile sprite can depend on all eight neighbours, even across chunks.
            // Resolve each affected position only once after the whole brush stroke.
            int block = x >> 5;
            uint bit = 1u << (x & 31);
            uint mask = bit | (bit << 1) | (bit >> 1);
            for (long row = (long)y - 1; row <= (long)y + 1; row++)
            {
                if (row < int.MinValue || row > int.MaxValue) continue;
                Queue(block, (int)row, mask);
                if (bit == 1 && x > int.MinValue) Queue(block - 1, (int)row, 1u << 31);
                if (bit == 1u << 31 && x < int.MaxValue) Queue(block + 1, (int)row, 1);
            }
            return;
        }
        int style = Resolve(x, y, after);
        if (Resolve(x, y, before) != style) SetSurface(x, y, style);
    }

    private void Queue(int block, int y, uint bits) =>
        CollectionsMarshal.GetValueRefOrAddDefault(_resolve, (block, y), out _) |= bits;

    private Chunk AddChunk((int, int) key)
    {
        var chunk = _spare ?? new Chunk();
        _spare = null;
        _chunks.Add(key, chunk);
        return chunk;
    }

    // During a full rebuild all old bits have already been cleared. Consecutive cells of
    // a painted row usually share a chunk, so only look it up when crossing a boundary.
    private void LoadCells(Tilemap map)
    {
        Chunk? chunk = null;
        (int, int) previous = default;
        bool allSolid = _atlas.Count == 0 && _terrain.Count == 0 && PassableTerrainIds.Count == 0 && PassableTiles.Count == 0;
        for (int i = 0; i < map.CellCount; i++)
        {
            var (x, y, value) = map.CellAt(i);
            int style = allSolid ? 0 : Resolve(x, y, value);
            if (style < 0) continue;
            var key = (x >> 5, y >> 5);
            if (chunk == null || key != previous)
            {
                if (!_chunks.TryGetValue(key, out chunk)) chunk = AddChunk(key);
                MarkDirty(key, chunk);
                previous = key;
            }
            if (style > 0 && _surfaces[style].Parts != null)
                (chunk.Polygons ??= new()).Dirty[y & 31] |= 1u << (x & 31);
            else
            {
                chunk.Rows[y & 31] |= 1u << (x & 31);
                chunk.RectanglesDirty = true;
            }
            if (style > 0) chunk.SetStyle((y & 31) * 32 + (x & 31), style);
        }
    }

    private void SetSurface(int x, int y, int style)
    {
        var key = (x >> 5, y >> 5);
        if (!_chunks.TryGetValue(key, out var chunk))
        {
            if (style < 0) return;
            chunk = AddChunk(key);
        }
        int row = y & 31, column = x & 31;
        uint bit = 1u << column;
        int index = row * 32 + column;
        bool wasRect = (chunk.Rows[row] & bit) != 0;
        int old = chunk.Styles?[index] ?? 0;
        if (!wasRect && old == 0) old = -1;
        if (old == style) return;
        if (style > 0 && _surfaces[style].Frame is { } frame)
        {
            if (old == frame.SingleStyle) return;
            if (frame.FillsGap(chunk, index, style)) style = frame.SingleStyle;
        }
        if (old > 0 || style > 0) chunk.SetStyle(index, style);
        bool polygon = style > 0 && _surfaces[style].Parts != null;
        if (polygon || (!wasRect && old > 0))
        {
            uint dirty = bit;
            if ((old > 0 && _surfaces[old].Frame != null) || (polygon && _surfaces[style].Frame != null))
            {
                // The left divider can change width, the right tile can become a head,
                // and the preceding run can grow or shrink. Nothing crosses a chunk edge.
                int[] styles = chunk.Styles!;
                if (column < 31 && _surfaces[styles[index + 1]].Frame is { } next)
                {
                    dirty |= bit << 1;
                    // Inserting before a pair can also change its last tile.
                    if (next.SkipPairs) dirty |= bit << 2;
                }
                if (column > 0 && _surfaces[styles[index - 1]].Frame != null)
                {
                    int start = styles.AsSpan(index - column, column).LastIndexOfAnyExcept(styles[index - 1]) + 1;
                    dirty |= (bit >> 1) | (1u << start);
                }
            }
            (chunk.Polygons ??= new()).Dirty[row] |= dirty;
        }
        bool isRect = !polygon && style >= 0;
        chunk.RectanglesDirty |= wasRect || isRect;
        if (isRect) chunk.Rows[row] |= bit;
        else chunk.Rows[row] &= ~bit;
        MarkDirty(key, chunk);
    }

    private void MarkDirty((int, int) key, Chunk chunk)
    {
        if (chunk.Pending) return;
        chunk.Pending = true;
        _dirty.Add(key);
    }

    /// <summary>Request a full refresh after editing filters, rules or their materials from code.</summary>
    [field: NonSerialized] internal uint RuleVersion { get; private set; }
    public void Refresh()
    {
        RuleVersion++;
        _rebuild = true;
    }

    /// <inheritdoc/>
    public override void OnValidate()
    {
        Refresh();
        base.OnValidate();
    }

    /// <inheritdoc/>
    public override void OnDisable()
    {
        base.OnDisable();
        Unbind();
    }

    /// <inheritdoc/>
    public override void OnDispose()
    {
        Unbind();
        base.OnDispose();
    }

    private void Unbind()
    {
        if (_map is not null) _map.CellChanged -= Changed;
        _map = null;
        _cellStorage = null;
        _rules = null;
        _brushes = null;
        _resolve.Clear();
        _terrains = _tiles = null;
        _rebuild = true;
    }

    /// <inheritdoc/>
    protected override float ComputeDensity() => 1f;

    /// <inheritdoc/>
    protected override B2ShapeId CreateShape(B2BodyId bodyId, ref B2ShapeDef def)
    {
        _body = bodyId;
        _definition = def;
        _definition.updateBodyMass = false;
        _rebuild = true;
        ProcessTilemapChanges();
        // All shapes configure their events individually. Returning one representative
        // would let Collider2D overwrite that shape's per-contour pre-solve setting.
        return default;
    }

    /// <inheritdoc/>
    protected override void DestroyCreatedShapes()
    {
        foreach (var chunk in _chunks.Values)
        {
            ReleaseRectangles(chunk);
            if (chunk.Polygons != null)
                foreach (var tile in chunk.Polygons.Cells.Values) ReleaseTile(tile);
        }
        _chunks.Clear();
        _platforms.Clear();
        _dirty.Clear();
        _spare = null;
        _filter?.Release();
        _filter = null;
        ShapeCount = 0;
        if (B2Worlds.b2Body_IsValid(_body)) UpdateMass();
        _body = default;
        _definition = default;
        ClearShapeId();
        _rebuild = true;
    }

    private void UpdateMass()
    {
        if (B2Bodies.b2Body_GetType(_body) == B2BodyType.b2_dynamicBody)
            B2Bodies.b2Body_ApplyMassFromShapes(_body);
    }

    private void ReleaseShape(B2ShapeId id, bool oneWay)
    {
        if (oneWay) _platforms.Remove(id.index1);
        if (!B2Worlds.b2Shape_IsValid(id)) return;
        B2Shapes.b2DestroyShape(id, updateBodyMass: false);
        ShapeCount--;
    }

    private void ReleaseTile(in TileGeometry tile, int first = 0)
    {
        if (tile.Shapes.Length == 0) return;
        for (int i = first; i < tile.Parts.Count; i++)
            ReleaseShape(tile.Shapes[i], tile.Parts[i].Contact.OneWay);
    }

    private void ReleaseRectangles(Chunk chunk)
    {
        for (int i = 0; i < chunk.Parts.Count; i++)
        {
            var part = chunk.Parts[i];
            ReleaseShape(part.Shape, part.OneWay);
        }
        chunk.Parts.Clear();
        chunk.Vertices.Clear();
    }

    /// <inheritdoc/>
    [HotPath]
    public override void LateUpdate() => ProcessTilemapChanges();

    // GetComponentInParent boxes the component-cache enumerator on hits. Reuse a typed
    // buffer so grid insertion, removal and reparenting are still observed without GC.
    private Grid? FindGrid()
    {
        for (GameObject? go = GameObject; go is not null; go = go.Parent)
        {
            go.GetComponents(_grids);
            if (_grids.Count != 0) return _grids[0];
        }
        return null;
    }

    /// <summary>Flush pending edits before a same-frame physics query. Returns the number of chunks processed.</summary>
    public int ProcessTilemapChanges()
    {
        var map = _map is { IsDisposed: false } ? _map : GetComponent<Tilemap>();
        if (!ReferenceEquals(map, _map))
        {
            Unbind();
            _map = map;
            if (map is not null) map.CellChanged += Changed;
        }
        Grid? grid = FindGrid();
        Float3 size = grid?.CellSize ?? new Float3(1, 1, 0);
        GridLayout layout = grid?.Layout ?? GridLayout.Rectangle;
        Float3 scale = Transform.LossyScale;
        TileSet? set = map?.TileSet.Res;
        bool rebuild = _rebuild || !ReferenceEquals(set, _set) || _setVersion != (set?.Version ?? 0) || !ReferenceEquals(_cellStorage, map?.CellStorage) ||
            !ReferenceEquals(_terrains, PassableTerrainIds) || !ReferenceEquals(_tiles, PassableTiles) ||
            !ReferenceEquals(_rules, Rules) || (_atlas.Count != 0 &&
                (_brushVersion != map?.BrushVersion || !ReferenceEquals(_brushes, map?.ActiveBrushes)));
        if (rebuild)
        {
            _cellStorage = map?.CellStorage;
            _terrains = PassableTerrainIds;
            _tiles = PassableTiles;
            _resolve.Clear();
            CompileRules(set);
            foreach (var pair in _chunks)
            {
                pair.Value.InvalidateGeometry();
                Array.Clear(pair.Value.Rows);
                if (pair.Value.Styles != null) Array.Clear(pair.Value.Styles);
                pair.Value.StyledCount = 0;
                MarkDirty(pair.Key, pair.Value);
            }
            if (SharedMaterial is { IsDisposed: false } shared)
            {
                _definition.material.friction = shared.Friction;
                _definition.material.restitution = shared.Restitution;
            }
            if (map is not null) LoadCells(map);
            _rebuild = false;
        }
        else if (_resolve.Count != 0 && map is not null)
        {
            foreach (var row in _resolve)
            {
                int y = row.Key.Y;
                for (uint bits = row.Value; bits != 0; bits &= bits - 1)
                {
                    int x = (row.Key.Block << 5) + BitOperations.TrailingZeroCount(bits);
                    SetSurface(x, y, Resolve(x, y, map.GetCell(x, y)));
                }
            }
            _resolve.Clear();
        }
        if (size != _cellSize || layout != _layout || scale != _scale || Offset != _offset)
        {
            rebuild = true;
            _offset = Offset;
            _cellSize = size;
            _layout = layout;
            _scale = scale;
            foreach (var pair in _chunks)
            {
                pair.Value.InvalidateGeometry();
                MarkDirty(pair.Key, pair.Value);
            }
        }

        int count = _dirty.Count;
        if (count == 0) return 0;
        bool live = B2Worlds.b2Body_IsValid(_body);
        // No contact can be created between two static bodies. Avoid queuing thousands
        // of proxies while loading a static map. A later rigidbody queues its own shapes.
        if (live)
            _definition.invokeContactCreation = IsTrigger || GameObject.Scene?.Physics2D.BodyCount != 0 ||
                B2Bodies.b2Body_GetType(_body) != B2BodyType.b2_staticBody;
        foreach (var key in _dirty)
        {
            Chunk chunk = _chunks[key];
            chunk.Pending = false;
            if (chunk.RectanglesDirty)
            {
                ReleaseRectangles(chunk);
                BakeRectangles(grid, key, chunk, live);
                chunk.RectanglesDirty = false;
            }
            if (chunk.Polygons is { } tiles)
                UpdatePolygons(grid, key, chunk.Styles!, tiles, live);
            if (chunk.Parts.Count == 0 && chunk.Polygons is not { Cells.Count: > 0 })
            {
                _chunks.Remove(key);
                // Bound reuse to one empty chunk for repeated painting and erasing at a frontier.
                _spare = chunk;
            }
        }
        _dirty.Clear();
        if (live) UpdateMass();
        return count;
    }

    private Float2 Corner(Grid? grid, int x, int y)
    {
        Float3 p = grid?.CellToLocal(x, y) ?? new Float3(x, y, 0);
        return new Float2(p.X, p.Y) + Offset;
    }

    private void UpdatePolygons(Grid? grid, (int X, int Y) key, int[] styles, PolygonTiles tiles,
        bool live)
    {
        // Every Grid layout is affine. Compute one basis at the origin so that a
        // 32-cell rail doesn't magnify rounding error from subtracting distant corners.
        var column = grid?.CellToLocal(1, 0) ?? new Float3(1, 0, 0);
        var row = grid?.CellToLocal(0, 1) ?? new Float3(0, 1, 0);
        Float2 axisX = new(column.X, column.Y), axisY = new(row.X, row.Y);
        Float2 dx = default, dy = default;
        if (live)
        {
            Float2 zero = LocalPointToBodyLocal(Float2.Zero);
            dx = LocalPointToBodyLocal(axisX) - zero;
            dy = LocalPointToBodyLocal(axisY) - zero;
        }
        for (int y = 0; y < 32; y++)
        {
            for (uint bits = tiles.Dirty[y]; bits != 0; bits &= bits - 1)
            {
                int x = BitOperations.TrailingZeroCount(bits);
                int index = y * 32 + x;
                bool existed = tiles.Cells.TryGetValue(index, out var previous);
                var surface = _surfaces[styles[index]];
                var parts = surface.Frame?.Parts(styles, index) ?? surface.Parts;
                int keep = 0;
                if (existed)
                {
                    if (!tiles.Rebuild && surface.Frame != null)
                    {
                        if (ReferenceEquals(previous.Parts, parts)) continue;
                        int common = Math.Min(previous.Parts.Count, parts!.Count);
                        while (keep < common && ReferenceEquals(previous.Parts[keep], parts[keep]))
                            keep++;
                    }
                    ReleaseTile(previous, keep);
                }
                if (parts == null)
                {
                    if (existed)
                    {
                        tiles.Cells.Remove(index);
                        tiles.Spare = previous.Shapes;
                    }
                    continue;
                }

                B2ShapeId[] ids = existed ? previous.Shapes : tiles.Spare ?? [];
                if (!existed) tiles.Spare = null;
                int capacity = surface.Frame?.Capacity ?? parts.Count;
                if (live && ids.Length < capacity) ids = new B2ShapeId[capacity];
                int left = (key.X << 5) + x, bottom = (key.Y << 5) + y;
                Float2 origin = Corner(grid, left, bottom);
                var tile = new TileGeometry(parts, ids, origin, axisX, axisY);
                if (live && keep < parts.Count)
                {
                    Float2 local = LocalPointToBodyLocal(origin);
                    for (int i = keep; i < parts.Count; i++)
                    {
                        var polygon = parts[i].Project(local, dx, dy);
                        ids[i] = polygon.count < 3 ? default : AddShape(_body, in polygon, parts[i].Contact);
                    }
                }
                tiles.Cells[index] = tile;
            }
            tiles.Dirty[y] = 0;
        }
        tiles.Rebuild = false;
    }

    // Each row fits in one word. Extend the first horizontal run as far up as it fits,
    // then remove exactly those bits. Holes and isolated diagonal cells stay separate.
    private void BakeRectangles(Grid? grid, (int X, int Y) key, Chunk chunk, bool live)
    {
        Span<uint> rows = stackalloc uint[32];
        chunk.Rows.CopyTo(rows);

        Span<Float2> vertices = stackalloc Float2[4];
        int[]? styles = chunk.StyledCount == 0 ? null : chunk.Styles;
        for (int y = 0; y < 32; y++)
        {
            while (rows[y] != 0)
            {
                int x = BitOperations.TrailingZeroCount(rows[y]);
                int left = (key.X << 5) + x, bottom = (key.Y << 5) + y;
                int style = styles?[y * 32 + x] ?? 0;
                var surface = _surfaces[style];
                int width = BitOperations.TrailingZeroCount(~(rows[y] >> x));
                if (styles != null) width = MatchingWidth(styles, y * 32 + x, width, style);
                uint mask = (uint.MaxValue >> (32 - width)) << x;
                int end = y;
                do { rows[end++] &= ~mask; }
                while (end < 32 && (rows[end] & mask) == mask &&
                    (styles == null || MatchingWidth(styles, end * 32 + x, width, style) == width));

                int right = left + width, top = (key.Y << 5) + end;
                vertices[0] = Corner(grid, left, bottom);
                vertices[1] = Corner(grid, right, bottom);
                vertices[2] = Corner(grid, right, top);
                vertices[3] = Corner(grid, left, top);
                B2ShapeId id = live ? AddShape(vertices, surface.Contact) : default;
                chunk.Parts.Add(new Part(chunk.Vertices.Count, 4, id, surface.Contact.OneWay));
                chunk.Vertices.AddRange(vertices);
            }
        }

        static int MatchingWidth(int[] styles, int start, int width, int style)
        {
            int mismatch = styles.AsSpan(start, width).IndexOfAnyExcept(style);
            return mismatch < 0 ? width : mismatch;
        }
    }

    private B2ShapeId AddShape(ReadOnlySpan<Float2> vertices, Contact surface)
    {
        Span<B2Vec2> points = stackalloc B2Vec2[TilePolygonDecomposer.MaxConvexVertices];
        for (int i = 0; i < vertices.Length; i++)
        {
            Float2 local = LocalPointToBodyLocal(vertices[i]);
            points[i] = new B2Vec2(local.X, local.Y);
        }
        B2Hull hull = B2Hulls.b2ComputeHull(points, vertices.Length);
        if (hull.count < 3) return default;
        B2Polygon polygon = B2Geometries.b2MakePolygon(in hull, 0f);
        return AddShape(_body, in polygon, surface);
    }

    private B2ShapeId AddShape(B2BodyId body, in B2Polygon polygon, Contact surface)
    {
        var def = _definition;
        if (surface.Material is { IsDisposed: false } material)
        {
            def.material.friction = material.Friction;
            def.material.restitution = material.Restitution;
        }
        def.enablePreSolveEvents |= surface.OneWay && !IsTrigger;
        B2ShapeId id = B2Shapes.b2CreatePolygonShape(body, in def, in polygon);
        ConfigureShapeEvents(id, def.enablePreSolveEvents);
        if (B2Worlds.b2Shape_IsValid(id))
        {
            ShapeCount++;
            if (surface.OneWay && !IsTrigger)
            {
                // Keep the lease until the body is released. Repeatedly erasing
                // and repainting the last platform must not allocate a new callback.
                _filter ??= PlatformFilter.Acquire(B2Bodies.b2Body_GetWorld(body));
                _platforms.Add(id.index1);
            }
        }
        return id;
    }

    /// <inheritdoc/>
    public override void DrawGizmosSelected()
    {
        if (!EnabledInHierarchy) return;
        if (!Application.IsPlaying) ProcessTilemapChanges();
        if (_chunks.Count == 0 || !TryPushColliderGizmoMatrix()) return;
        foreach (var chunk in _chunks.Values)
        {
            if (chunk.Polygons is { } tiles)
            {
                foreach (var tile in tiles.Cells.Values)
                {
                    foreach (var piece in tile.Parts)
                    {
                        var color = piece.Contact.OneWay ? Color.Yellow : GizmoColor;
                        var part = piece.Vertices;
                        Float2 a = tile.Project(part[^1]);
                        for (int j = 0; j < part.Count; j++)
                        {
                            Float2 b = tile.Project(part[j]);
                            Debug.DrawLine(new Float3(a.X, a.Y, 0), new Float3(b.X, b.Y, 0), color);
                            a = b;
                        }
                    }
                }
            }
            for (int i = 0; i < chunk.Parts.Count; i++)
            {
                Part part = chunk.Parts[i];
                Float2 a = chunk.Vertices[part.Start + part.Count - 1];
                for (int j = 0; j < part.Count; j++)
                {
                    Float2 b = chunk.Vertices[part.Start + j];
                    Debug.DrawLine(new Float3(a.X, a.Y, 0), new Float3(b.X, b.Y, 0),
                        part.OneWay ? Color.Yellow : GizmoColor);
                    a = b;
                }
            }
        }
        Debug.PopMatrix();
    }
}
