// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps;

public sealed partial class TerrainTilemap
{
    private sealed class Chunk : IDisposable
    {
        internal readonly HashSet<(int X, int Y)> Points = [];
        internal bool Dirty = true;
        internal Mesh? Mesh;
        internal MeshRenderable? Draw;
        internal Float4x4 World;

        public void Dispose()
        {
            if (Mesh is { IsDisposed: false }) Mesh.Dispose();
            Mesh = null;
            Draw = null;
        }
    }

    [NonSerialized] private Texture2D? _starter;
    [NonSerialized] private Texture2D? _bound;
    [NonSerialized] private PropertyState? _properties;
    [NonSerialized] private int _columns, _rows;
    [NonSerialized] private Float3 _size;
    [NonSerialized] private GridLayout _layout;

    /// <summary>Number of columns actually used, including the built-in atlas.</summary>
    public int AtlasColumns => Atlas.IsExplicitNull ? StarterAtlas.Columns : Math.Max(1, Columns);
    /// <summary>Number of rows actually used, including the built-in atlas.</summary>
    public int AtlasRows => Atlas.IsExplicitNull ? StarterAtlas.Rows : Math.Max(1, Rows);

    /// <summary>Get the shared atlas for the painter or render pass. Requires an active graphics device.</summary>
    public Texture2D? GetAtlas()
    {
        if (Graphics.IsHeadless) return null;
        if (!Atlas.IsExplicitNull) return Atlas.Res;
        if (_starter is not { IsDisposed: false }) _starter = StarterAtlas.Create();
        return _starter;
    }

    /// <inheritdoc/>
    [HotPath]
    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        EnsureIndex();
        if (_chunks.Count == 0) return;
        Texture2D? texture = GetAtlas();
        if (texture is not { IsDisposed: false }) return;
        Grid? grid = GetComponentInParent<Grid>(includeSelf: true);
        Prepare(texture, grid);
        Float4x4 world = Transform.LocalToWorldMatrix;
        RenderableSortKey sort = SpriteSorting.ResolveSortKey(this, SortingLayer, SortingOrder);
        foreach (Chunk chunk in _chunks.Values)
        {
            if (chunk.Dirty) Bake(chunk, grid, texture);
            if (chunk.Mesh is not { IsDisposed: false }) continue;
            if (chunk.Draw == null || chunk.World != world || chunk.Draw.GetLayer() != GameObject.LayerIndex)
                CreateDraw(chunk, world);
            chunk.Draw!.SetSortKey(sort);
            renderables.Add(chunk.Draw);
        }
    }

    private void Prepare(Texture2D texture, Grid? grid)
    {
        Float3 size = grid is { IsDisposed: false } ? grid.CellSize : new Float3(1f, 1f, 0f);
        GridLayout layout = grid is { IsDisposed: false } ? grid.Layout : GridLayout.Rectangle;
        if (ReferenceEquals(texture, _bound) && _columns == AtlasColumns && _rows == AtlasRows &&
            size == _size && layout == _layout) return;
        _bound = texture;
        _columns = AtlasColumns;
        _rows = AtlasRows;
        _size = size;
        _layout = layout;
        _properties ??= new PropertyState();
        _properties.SetTexture("_MainTex", texture);
        Refresh();
    }

    private void CreateDraw(Chunk chunk, Float4x4 world)
    {
        chunk.World = world;
        chunk.Draw = new MeshRenderable(chunk.Mesh!, SpriteRenderer.DefaultSpriteMaterial, world,
            GameObject.LayerIndex, _properties, shadowCastingMode: ShadowCastingMode.Off, receiveShadows: false);
    }

    private void Bake(Chunk chunk, Grid? grid, Texture2D texture)
    {
        int count = chunk.Points.Count;
        var vertices = new Float3[count * 4];
        var uv = new Float2[count * 4];
        var colors = new Color32[count * 4];
        var indices = new uint[count * 6];
        int n = 0;
        float du = 0.5f / texture.Width, dv = 0.5f / texture.Height;
        foreach (var (x, y) in chunk.Points)
        {
            int tile = GetTileIndex(x, y);
            if (tile < 0 || tile / _columns >= _rows) continue;
            int col = tile % _columns, row = tile / _columns;
            float left = (float)col / _columns + du, right = (float)(col + 1) / _columns - du;
            // The top of the first atlas row is V=1 in an imported XEngine texture.
            float top = (float)(_rows - row) / _rows - dv, bottom = (float)(_rows - row - 1) / _rows + dv;
            int v = n * 4;
            vertices[v] = Position(x, y);
            vertices[v + 1] = Position(x + 1, y);
            vertices[v + 2] = Position(x + 1, y + 1);
            vertices[v + 3] = Position(x, y + 1);
            uv[v] = new Float2(left, bottom);
            uv[v + 1] = new Float2(right, bottom);
            uv[v + 2] = new Float2(right, top);
            uv[v + 3] = new Float2(left, top);
            colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = new Color32(255, 255, 255, 255);
            int t = n++ * 6;
            indices[t] = (uint)v;
            indices[t + 1] = (uint)v + 1;
            indices[t + 2] = (uint)v + 2;
            indices[t + 3] = (uint)v + 2;
            indices[t + 4] = (uint)v + 3;
            indices[t + 5] = (uint)v;
        }
        if (n == 0) chunk.Dispose();
        else
        {
            if (n != count)
            {
                Array.Resize(ref vertices, n * 4);
                Array.Resize(ref colors, n * 4);
                Array.Resize(ref uv, n * 4);
                Array.Resize(ref indices, n * 6);
            }
            Mesh mesh = chunk.Mesh ??= new Mesh();
            mesh.Vertices = vertices;
            mesh.UV = uv;
            mesh.Colors32 = colors;
            mesh.Indices = indices;
            mesh.RecalculateBounds();
            mesh.Upload();
        }
        chunk.Dirty = false;

        Float3 Position(int x, int y) => grid is { IsDisposed: false } ? grid.CellToLocal(x, y) : new Float3(x, y, 0);
    }
}
