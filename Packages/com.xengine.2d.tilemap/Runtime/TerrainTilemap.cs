// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Tilemaps;

/// <summary>A sparse terrain layer. The scene stores brush IDs, never resolved edge sprites.</summary>
[AddComponentMenu("2D/Terrain Tilemap")]
[ComponentIcon("\uf00a")]
public sealed partial class TerrainTilemap : MonoBehaviour
{
    /// <summary>Zero-based, row-major atlas from top left. Empty uses the built-in pixel tiles.</summary>
    public AssetRef<Texture2D> Atlas;
    /// <summary>Columns in the custom atlas.</summary>
    public int Columns = 8;
    /// <summary>Rows in the custom atlas.</summary>
    public int Rows = 18;
    /// <summary>Stable IDs and optional rule overrides. Call Refresh after editing via script.</summary>
    public List<TerrainBrush> Brushes = TerrainBrush.Starter();
    /// <summary>2D render layer ID.</summary>
    public int SortingLayer;
    /// <summary>In-layer draw order.</summary>
    public int SortingOrder;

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

    /// <summary>Zero is empty, positive is a terrain ID, negative is a fixed tile encoded as ~index.</summary>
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
                if (_chunks.TryGetValue((cx, cy), out Chunk? dirty)) dirty.Dirty = true;
        CellChanged?.Invoke(x, y, before, value);
        return true;
    }

    /// <summary>Place an exact atlas tile, independent of neighbour changes.</summary>
    public bool SetTile(int x, int y, int tile)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tile);
        return SetCell(x, y, ~tile);
    }

    /// <summary>Read the resolved atlas index, or -1 for empty or unassigned terrain.</summary>
    public int GetTileIndex(int x, int y) => GetTileIndex(x, y, null);

    /// <summary>Resolve a prospective edit and its neighbours without changing cells, meshes or undo state.</summary>
    public int GetTileIndex(int x, int y, IReadOnlyDictionary<(int, int), int>? edits)
    {
        int value = ReadCell(x, y, edits);
        if (value <= 0) return ~value;
        for (int i = 0; i < Brushes.Count; i++)
            if (Brushes[i]?.Id == value) return Brushes[i].Resolve(this, x, y, edits);
        return -1;
    }

    /// <summary>Raw edge and diagonal matches to an ID. Zero matches empty cells.</summary>
    public Neighbours Connections(int x, int y, int id) => Connections(x, y, id, null);

    private int ReadCell(int x, int y, IReadOnlyDictionary<(int, int), int>? edits) =>
        edits != null && edits.TryGetValue((x, y), out int value) ? value : GetCell(x, y);

    internal Neighbours Connections(int x, int y, int id, IReadOnlyDictionary<(int, int), int>? edits)
    {
        Neighbours mask = 0;
        if (ReadCell(x, y + 1, edits) == id) mask |= Neighbours.North;
        if (ReadCell(x + 1, y, edits) == id) mask |= Neighbours.East;
        if (ReadCell(x, y - 1, edits) == id) mask |= Neighbours.South;
        if (ReadCell(x - 1, y, edits) == id) mask |= Neighbours.West;
        if (ReadCell(x + 1, y + 1, edits) == id) mask |= Neighbours.NorthEast;
        if (ReadCell(x + 1, y - 1, edits) == id) mask |= Neighbours.SouthEast;
        if (ReadCell(x - 1, y - 1, edits) == id) mask |= Neighbours.SouthWest;
        if (ReadCell(x - 1, y + 1, edits) == id) mask |= Neighbours.NorthWest;
        return mask;
    }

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
        _index.Clear();
        ReleaseChunks();
    }

    /// <summary>Re-evaluate all chunks after modifying the brush list in code.</summary>
    public void Refresh()
    {
        foreach (var chunk in _chunks.Values) chunk.Dirty = true;
    }

    /// <inheritdoc/>
    public override void OnValidate() => _indexed = null;

    /// <inheritdoc/>
    public override void OnDispose()
    {
        ReleaseChunks();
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
