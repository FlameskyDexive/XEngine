// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tile3D;

/// <summary>
/// Scene host component driving a layered <see cref="TileLayerPipeline"/> and generating chunked
/// extruded 3D tile meshes under child <see cref="GameObject"/>s. Supports live cell painting and
/// incremental dirty-chunk rebuilds.
/// </summary>
[AddComponentMenu("Tile3D/Tile3D World Builder")]
public sealed class Tile3DWorldBuilder : MonoBehaviour
{
    [SerializeField] private int _width = 32;
    [SerializeField] private int _height = 32;
    [SerializeField] private int _seed = 2027;
    [SerializeField] private int _chunkSize = 16;
    [SerializeField] private float _cellSize = 1f;
    [SerializeField] private float _wallHeight = 1.25f;
    [SerializeField] private float _baseY;
    [SerializeField] private float _uvScale = 0.5f;
    [SerializeField] private bool _generateWalls = true;
    [SerializeField] private bool _mergeRuns = true;
    [SerializeField] private bool _generateBottomCap;
    [SerializeField] private bool _generateColliders = true;
    [SerializeField] private bool _buildOnStart = true;
    [SerializeField] private string _primaryLayerName = "Land";
    [SerializeField] private AssetRef<Material> _material;

    [SerializeIgnore] private TileLayerPipeline _pipeline = TileLayerPipeline.CreateDefaultIslandPipeline();
    [SerializeIgnore] private readonly Dictionary<long, GameObject> _chunks = new();
    [SerializeIgnore] private readonly Dictionary<long, Mesh> _chunkMeshes = new();
    [SerializeIgnore] private readonly HashSet<long> _dirtyChunks = new();

    public int Width { get => _width; set => _width = Math.Max(1, value); }
    public int Height { get => _height; set => _height = Math.Max(1, value); }
    public int Seed { get => _seed; set => _seed = value; }
    public int ChunkSize { get => _chunkSize; set => _chunkSize = Math.Max(1, value); }
    public float CellSize { get => _cellSize; set => _cellSize = MathF.Max(0.05f, value); }
    public float WallHeight { get => _wallHeight; set => _wallHeight = MathF.Max(0f, value); }
    public float BaseY { get => _baseY; set => _baseY = value; }
    public float UvScale { get => _uvScale; set => _uvScale = MathF.Max(0.01f, value); }
    public bool GenerateWalls { get => _generateWalls; set => _generateWalls = value; }
    public bool MergeRuns { get => _mergeRuns; set => _mergeRuns = value; }
    public bool GenerateBottomCap { get => _generateBottomCap; set => _generateBottomCap = value; }
    public bool GenerateColliders { get => _generateColliders; set => _generateColliders = value; }
    public bool BuildOnStart { get => _buildOnStart; set => _buildOnStart = value; }
    public string PrimaryLayerName { get => _primaryLayerName; set => _primaryLayerName = value ?? "Land"; }
    public AssetRef<Material> Material { get => _material; set => _material = value; }

    public TileLayerPipeline Pipeline
    {
        get => _pipeline;
        set => _pipeline = value ?? TileLayerPipeline.CreateDefaultIslandPipeline();
    }

    public int LastChunkCount { get; private set; }
    public int LastVertexCount { get; private set; }
    public int LastTriangleCount { get; private set; }
    public double LastBuildMilliseconds { get; private set; }
    public int DirtyChunkCount => _dirtyChunks.Count;

    public override void Start()
    {
        if (_buildOnStart) Rebuild();
    }

    public override void OnRemovedFromScene()
    {
        ClearChunks();
    }

    /// <summary>Evaluates the full layer pipeline and rebuilds all chunk meshes.</summary>
    public void Rebuild()
    {
        Stopwatch sw = Stopwatch.StartNew();
        _pipeline.Evaluate(_width, _height, _seed);
        RebuildAllMeshChunks();
        sw.Stop();
        LastBuildMilliseconds = sw.Elapsed.TotalMilliseconds;
    }

    /// <summary>Paints a single cell in the named layer and marks affected chunk(s) dirty.</summary>
    public void PaintCell(string layerName, int x, int y, bool occupied)
    {
        TileGrid2D? grid = _pipeline.GetLayer(layerName);
        if (grid == null || !grid.InBounds(x, y)) return;
        if (grid.Get(x, y) == occupied) return;
        grid.Set(x, y, occupied);

        if (!string.Equals(layerName, _primaryLayerName, StringComparison.Ordinal)) return;
        MarkCellAndNeighborsDirty(x, y);
    }

    /// <summary>Rebuilds only chunks dirtied by <see cref="PaintCell"/> calls.</summary>
    public void RebuildDirtyChunks()
    {
        if (_dirtyChunks.Count == 0) return;
        TileGrid2D? grid = _pipeline.GetLayer(_primaryLayerName);
        if (grid == null)
        {
            _dirtyChunks.Clear();
            return;
        }

        Stopwatch sw = Stopwatch.StartNew();
        TileMeshBuildOptions opts = CurrentMeshOptions();
        foreach (long key in _dirtyChunks)
        {
            UnpackChunkKey(key, out int cx, out int cy);
            BuildOrUpdateSingleChunk(grid, cx, cy, in opts);
        }
        _dirtyChunks.Clear();
        RecalculateTotals();
        sw.Stop();
        LastBuildMilliseconds = sw.Elapsed.TotalMilliseconds;
    }

    /// <summary>Converts a local world position (relative to this builder) into integer grid indices.</summary>
    public (int X, int Y) WorldToGrid(Float3 worldPosition)
    {
        Float3 origin = GameObject is not null ? GameObject.Transform.Position : Float3.Zero;
        float cell = MathF.Max(0.05f, _cellSize);
        int gx = (int)MathF.Floor((worldPosition.X - origin.X) / cell);
        int gy = (int)MathF.Floor((worldPosition.Z - origin.Z) / cell);
        return (gx, gy);
    }

    /// <summary>Returns the center world position on top of grid cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public Float3 GridToWorld(int x, int y)
    {
        Float3 origin = GameObject is not null ? GameObject.Transform.Position : Float3.Zero;
        float cell = MathF.Max(0.05f, _cellSize);
        return new Float3(
            origin.X + (x + 0.5f) * cell,
            origin.Y + _baseY + _wallHeight,
            origin.Z + (y + 0.5f) * cell);
    }

    public TileGrid2D? GetPrimaryGrid() => _pipeline.GetLayer(_primaryLayerName);

    public void ClearChunks()
    {
        foreach (KeyValuePair<long, Mesh> kv in _chunkMeshes)
        {
            if (!kv.Value.IsDisposed) kv.Value.Dispose();
        }
        _chunkMeshes.Clear();

        foreach (KeyValuePair<long, GameObject> kv in _chunks)
        {
            if (kv.Value.IsDisposed) continue;
            GameObject.Scene?.Remove(kv.Value);
            kv.Value.Dispose();
        }
        _chunks.Clear();
        _dirtyChunks.Clear();
        LastChunkCount = 0;
        LastVertexCount = 0;
        LastTriangleCount = 0;
    }

    private void RebuildAllMeshChunks()
    {
        ClearChunks();
        TileGrid2D? grid = _pipeline.GetLayer(_primaryLayerName);
        if (grid == null || GameObject is null) return;

        int size = Math.Max(1, _chunkSize);
        int chunksX = (grid.Width + size - 1) / size;
        int chunksY = (grid.Height + size - 1) / size;
        TileMeshBuildOptions opts = CurrentMeshOptions();

        for (int cy = 0; cy < chunksY; cy++)
        {
            for (int cx = 0; cx < chunksX; cx++)
                BuildOrUpdateSingleChunk(grid, cx, cy, in opts);
        }
        RecalculateTotals();
    }

    private void BuildOrUpdateSingleChunk(TileGrid2D grid, int cx, int cy, in TileMeshBuildOptions opts)
    {
        int size = Math.Max(1, _chunkSize);
        int sx = cx * size;
        int sy = cy * size;
        TileChunkMeshData data = TileMeshBuilder.BuildChunk(grid, sx, sy, sx + size, sy + size, cx, cy, in opts);
        long key = PackChunkKey(cx, cy);

        if (data.IsEmpty)
        {
            if (_chunkMeshes.Remove(key, out Mesh? oldMesh) && !oldMesh.IsDisposed) oldMesh.Dispose();
            if (_chunks.Remove(key, out GameObject? oldGo) && !oldGo.IsDisposed)
            {
                GameObject.Scene?.Remove(oldGo);
                oldGo.Dispose();
            }
            return;
        }

        if (!_chunks.TryGetValue(key, out GameObject? chunkGo) || chunkGo.IsDisposed)
        {
            chunkGo = new GameObject($"Tile3D_Chunk_{cx}_{cy}");
            chunkGo.SetParent(GameObject, worldPositionStays: false);
            _chunks[key] = chunkGo;
        }

        if (_chunkMeshes.TryGetValue(key, out Mesh? previous) && !previous.IsDisposed)
            previous.Dispose();

        Mesh mesh = data.ToEngineMesh($"Tile3D_Chunk_{cx}_{cy}");
        _chunkMeshes[key] = mesh;

        MeshRenderer renderer = chunkGo.GetComponent<MeshRenderer>() ?? chunkGo.AddComponent<MeshRenderer>();
        renderer.Mesh = mesh;
        if (renderer.Material.Res is null)
        {
            renderer.Material = _material.Res ?? new Material(Shader.LoadDefault(DefaultShader.Standard));
        }

        if (_generateColliders && chunkGo.GetComponent<MeshCollider>() is null)
            chunkGo.AddComponent<MeshCollider>();
    }

    private void RecalculateTotals()
    {
        int verts = 0;
        int tris = 0;
        foreach (KeyValuePair<long, Mesh> kv in _chunkMeshes)
        {
            if (kv.Value.IsDisposed) continue;
            verts += kv.Value.Vertices.Length;
            tris += kv.Value.Indices.Length / 3;
        }
        LastChunkCount = _chunkMeshes.Count;
        LastVertexCount = verts;
        LastTriangleCount = tris;
    }

    private TileMeshBuildOptions CurrentMeshOptions() => new()
    {
        CellSize = _cellSize,
        WallHeight = _wallHeight,
        BaseY = _baseY,
        UvScale = _uvScale,
        GenerateWalls = _generateWalls,
        MergeCoplanarRuns = _mergeRuns,
        GenerateBottomCap = _generateBottomCap,
    };

    private void MarkCellAndNeighborsDirty(int x, int y)
    {
        int size = Math.Max(1, _chunkSize);
        int cx = x / size;
        int cy = y / size;
        _dirtyChunks.Add(PackChunkKey(cx, cy));
        if (x % size == 0 && cx > 0) _dirtyChunks.Add(PackChunkKey(cx - 1, cy));
        if (y % size == 0 && cy > 0) _dirtyChunks.Add(PackChunkKey(cx, cy - 1));
        if ((x + 1) % size == 0 && x + 1 < _width) _dirtyChunks.Add(PackChunkKey(cx + 1, cy));
        if ((y + 1) % size == 0 && y + 1 < _height) _dirtyChunks.Add(PackChunkKey(cx, cy + 1));
    }

    private static long PackChunkKey(int cx, int cy) => ((long)cx << 32) | (uint)cy;
    private static void UnpackChunkKey(long key, out int cx, out int cy)
    {
        cx = (int)(key >> 32);
        cy = (int)(uint)key;
    }
}
