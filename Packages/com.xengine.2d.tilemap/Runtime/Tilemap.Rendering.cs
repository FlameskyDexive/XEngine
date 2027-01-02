// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

public partial class Tilemap
{
    private readonly record struct FrameSample(AnimatedTile Animation, int X, int Y, int Frame, int First);
    private readonly record struct AnimatedQuad(int Batch, int Vertex);

    private sealed class Chunk : IDisposable
    {
        internal readonly HashSet<(int X, int Y)> Points = [];
        internal readonly List<Batch> Batches = [];
        internal bool Dirty = true;
        internal bool ShadowsDirty = true;
        internal ShadowGeometry2D? Shadows;
        internal List<FrameSample>? Animations;
        internal List<AnimatedQuad>? AnimatedQuads;

        // Keep stable sprite batches intact. Only a texture, visibility or tile
        // output change requires regrouping or rebuilding geometry.
        internal bool UseAtlas;
        internal Sprite? RenderSprite(Sprite? source) => UseAtlas ? SpriteAtlas.GetRenderSprite(source) : source;

        internal bool NeedsRebuild(double time)
        {
            if (Animations == null) return false;
            for (int i = 0; i < Animations.Count; i++)
            {
                var sample = Animations[i];
                var animation = sample.Animation;
                int frame = animation.GetFrameIndex(time, sample.X, sample.Y);
                if (frame == sample.Frame) continue;
                int end = i + 1 < Animations.Count ? Animations[i + 1].First : AnimatedQuads?.Count ?? 0;
                if (animation.AnimatedSprites.Count == 0 || end == sample.First ||
                    RenderSprite(animation.AnimatedSprites[frame].Res) is not { } sprite ||
                    sprite.Texture.Res is not { } texture) return true;
                var uv = SpriteUV(sprite, texture);
                for (int j = sample.First; j < end; j++)
                {
                    var quad = AnimatedQuads![j];
                    var batch = Batches[quad.Batch];
                    if (!ReferenceEquals(texture, batch.Texture)) return true;
                    WriteUV(batch.Mesh.UV, quad.Vertex, uv);
                    batch.UploadUV = true;
                }
                Animations[i] = sample with { Frame = frame };
            }
            return false;
        }

        public void Dispose()
        {
            foreach (var batch in Batches) batch.Mesh.Dispose();
            Batches.Clear();
        }
    }

    // Mesh-local geometry is relative to Origin. Translating the model matrix back
    // puts the sort pivot in GetPosition without changing world bounds.
    private sealed class Batch : IRenderable
    {
        internal readonly Mesh Mesh = new();
        internal readonly PropertyState Properties = new();
        internal Float4x4 Model;
        internal Material Material = null!;
        internal GameObject Owner = null!;
        internal RenderableSortKey SortKey;
        internal uint Layers;
        public SpriteMaskInteraction MaskInteraction { get; internal set; }
        public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
        public bool ReceiveShadows => false;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;
        public GameObject GetOwner() => Owner;
        public int GetLayer() => Owner.LayerIndex;
        public Material GetMaterial() => Material;
        public uint GetRenderingLayerMask() => Layers;
        public RenderableSortKey GetSortKey() => SortKey;
        public Float3 GetPosition() => new(Model[0, 3], Model[1, 3], Model[2, 3]);

        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = true;
            bounds = Mesh.bounds.TransformBy(Model);
        }

        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh,
            out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = Properties;
            mesh = Mesh;
            model = Model;
            instanceData = null;
        }

        internal Texture2D? Texture;
        internal Float3 Origin;
        internal int Count;
        internal int Written;
        internal bool Upload, UploadUV;
    }

    private readonly record struct Quad(int X, int Y, Float4 UV, Color32 Color, float ExtraHeight, int Batch);
    [NonSerialized] private readonly List<Quad> _quads = [];
    [NonSerialized] private readonly Dictionary<(int Texture, Float3 Origin), int> _groups = [];
    [NonSerialized] private readonly List<TilemapRenderer> _renderers = new(1);
    [NonSerialized] private Texture2D? _starter;
    [NonSerialized] private Texture2D? _bound;
    [NonSerialized] private TileSet? _boundSet;
    [NonSerialized] private TilemapRenderer? _boundRenderer;
    [NonSerialized] private uint _setVersion, _propertiesVersion, _atlasVersion;
    [NonSerialized] private bool _useAtlas;
    [NonSerialized] private int _columns, _rows;
    [NonSerialized] private Float3 _size;
    [NonSerialized] private GridLayout _layout;
    [NonSerialized] private bool _individual, _batchRows;
    [NonSerialized] private float _origin;

    /// <summary>Number of columns actually used, including the built-in atlas.</summary>
    public int AtlasColumns => ActiveAtlas.IsExplicitNull ? StarterAtlas.Columns : Math.Max(1, TileSet.Res?.Columns ?? Columns);
    /// <summary>Number of rows actually used, including the built-in atlas.</summary>
    public int TextureRows => ActiveAtlas.IsExplicitNull ? StarterAtlas.Rows : Math.Max(1, TileSet.Res?.Rows ?? Rows);

    /// <summary>Logical palette height, including stable IDs retained when merging tiles.</summary>
    public int AtlasRows => ActiveLayout is { Slots.Length: > 0 } layout
        ? 1 + (layout.Slots.Length - 1) / AtlasColumns : TextureRows;

    private TileAtlasLayout? ActiveLayout => TileSet.Res is { } shared ? shared.AtlasLayout : AtlasLayout;

    /// <summary>Resolve a saved tile ID to a physical cell. Map data and rules keep the original ID.</summary>
    public int ResolveAtlasIndex(int id) => ActiveLayout?.Resolve(id) ?? id;

    /// <summary>Resolve the active atlas for drawing or painting.</summary>
    public Texture2D? GetAtlas()
    {
        if (Graphics.IsHeadless) return null;
        if (TileSet.Res is { } set)
        {
            if (!set.Atlas.IsExplicitNull) return set.Atlas.Res;
        }
        else if (!TileSet.IsExplicitNull) return null;
        else if (!Atlas.IsExplicitNull) return Atlas.Res;
        if (_starter is not { IsDisposed: false }) _starter = StarterAtlas.Create();
        return _starter;
    }

    internal Mesh? FirstMesh(int x, int y) =>
        _chunks.TryGetValue((x, y), out var chunk) && chunk.Batches.Count != 0 ? chunk.Batches[0].Mesh : null;

    internal int QuadCount(int x, int y)
    {
        int count = 0;
        if (_chunks.TryGetValue((x, y), out var chunk))
            foreach (var batch in chunk.Batches) count += batch.Count;
        return count;
    }

    /// <inheritdoc/>
    [HotPath]
    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        // Layers saved by the old painter have no renderer. A disabled explicit
        // renderer must still suppress this fallback.
        GameObject.GetComponents(_renderers);
        if (_renderers.Count == 0) PrepareChunks(null, camera, renderables);
    }

    [HotPath]
    internal void PrepareChunks(TilemapRenderer? renderer, Camera? camera, List<IRenderable>? output)
    {
        EnsureIndex();
        if (_chunks.Count == 0) return;
        Grid? grid = LayoutGrid;
        Float4x4 world = Transform.LocalToWorldMatrix;
        Prepare(renderer, camera, grid, world, output != null);
        var key = SpriteSorting.ResolveSortKey(this, renderer?.SortingLayer ?? SortingLayer,
            renderer?.SortingOrder ?? SortingOrder);
        Material? material = output == null ? null : renderer?.Material.Res ?? TileRendering.DefaultMaterial();
        double time = AnimationTime;
        foreach (var chunk in _chunks.Values)
        {
            if (chunk.Dirty || chunk.NeedsRebuild(time)) Bake(chunk, grid, time);
            if (output == null || material is null) continue;
            foreach (var batch in chunk.Batches)
            {
                if (batch.Texture is not { IsDisposed: false }) { chunk.Dirty = true; continue; }
                if (batch.Upload) batch.Mesh.Upload();
                else if (batch.UploadUV) TileRendering.UploadUV(batch.Mesh);
                batch.Upload = batch.UploadUV = false;
                batch.Model = _individual ? world * Float4x4.CreateTranslation(batch.Origin) : world;
                batch.Material = material;
                batch.Owner = GameObject;
                batch.Layers = renderer?.RenderingLayers.Mask ?? RenderingLayerMask.Everything.Mask;
                batch.SortKey = key;
                batch.MaskInteraction = renderer?.MaskInteraction ?? SpriteMaskInteraction.None;
                output.Add(batch);
            }
        }
    }

    private void Prepare(TilemapRenderer? renderer, Camera? camera, Grid? grid, Float4x4 world, bool drawing)
    {
        TileSet? set = TileSet.Res;
        Texture2D? texture = drawing ? GetAtlas() : _bound;
        Float3 size = grid?.CellSize ?? new Float3(1, 1, 0);
        GridLayout layout = grid?.Layout ?? GridLayout.Rectangle;
        bool individual = renderer?.RenderMode == TilemapRenderer.Mode.Individual;
        bool rows = individual && layout == GridLayout.Rectangle && world[1, 0] == 0 &&
            (camera is null || (camera.TransparencySort == Camera.TransparencySortMode.CustomAxis &&
                camera.TransparencySortAxis == Float3.UnitY));
        float origin = renderer?.YSortOrigin ?? 0;
        bool useAtlas = renderer == null || renderer.Material.IsExplicitNull && !renderer.HasPropertyBlock();
        if (useAtlas == _useAtlas && _atlasVersion == SpriteAtlas.BindingVersion && ReferenceEquals(_bound, texture) && ReferenceEquals(_boundSet, set) &&
            ReferenceEquals(_boundRenderer, renderer) && _setVersion == (set?.Version ?? 0) &&
            _propertiesVersion == (renderer?.PropertyVersion ?? 0) &&
            _columns == AtlasColumns && _rows == TextureRows && _size == size && _layout == layout &&
            _individual == individual && rows == _batchRows && origin == _origin) return;

        _atlasVersion = SpriteAtlas.BindingVersion;
        _useAtlas = useAtlas;
        _bound = texture;
        _boundSet = set;
        _setVersion = set?.Version ?? 0;
        _boundRenderer = renderer;
        _propertiesVersion = renderer?.PropertyVersion ?? 0;
        _columns = AtlasColumns;
        _rows = TextureRows;
        _size = size;
        _layout = layout;
        _individual = individual;
        _batchRows = rows;
        _origin = origin;
        MarkRenderChunksDirty();
    }

    private void Bake(Chunk chunk, Grid? grid, double time)
    {
        _groups.Clear();
        _quads.Clear();
        chunk.UseAtlas = _useAtlas;
        chunk.Dirty = false;
        chunk.Animations?.Clear();
        chunk.AnimatedQuads?.Clear();
        foreach (var (x, y) in chunk.Points)
        {
            int value = GetCell(x, y);
            int index = GetTileIndex(x, y);
            TileData? data = _boundSet?.GetTileData(index);
            bool direct = IsAssetCell(value);
            TileBase? asset = direct ? DirectTile(value) : data?.Tile.Res;
            if (asset is null && (direct || (data != null && !data.Tile.IsExplicitNull)))
            {
                // A newly assigned asset may still be streaming after a live edit.
                chunk.Dirty = true;
                continue;
            }
            asset = ResolveAsset(x, y, asset);
            AssetRef<Sprite> image = default;
            if (asset is GameObjectTile prefab && !Application.IsPlaying) image = prefab.Sprite;
            if (asset is AnimatedTile animation)
            {
                int count = animation.FrameCount;
                if (count == 0) continue;
                int frame = animation.GetFrameIndex(time, x, y);
                if (count > 1)
                {
                    var samples = chunk.Animations ??= [];
                    // Adjacent tiles at a uniform speed share one clock check.
                    if (animation.MaximumSpeed > animation.MinimumSpeed || samples.Count == 0 ||
                        !ReferenceEquals(samples[^1].Animation, animation))
                        samples.Add(new FrameSample(animation, x, y, frame, chunk.AnimatedQuads?.Count ?? 0));
                }
                if (animation.AnimatedSprites.Count != 0)
                {
                    image = animation.AnimatedSprites[frame];
                    if (image.IsExplicitNull) continue;
                }
                else
                {
                    asset = ResolveAsset(x, y, animation.Frames[frame]);
                    if (asset is not Tile) continue;
                }
            }
            Texture2D? texture = _bound;
            Color32 tint = Color.White;
            Float4 uv = new(0, 0, 1, 1);
            if (asset is Tile tile)
            {
                tint = (Color32)tile.Color;
                if (tile.AtlasIndex >= 0) index = tile.AtlasIndex;
                image = tile.Sprite;
            }
            if (index < 0 && image.IsExplicitNull && asset is Tile or GameObjectTile)
            {
                // Keep an unillustrated prefab brush visible in the editor.
                if (asset is GameObjectTile || asset is Tile entry && !entry.GameObject.IsExplicitNull)
                {
                    if (Application.IsPlaying) continue;
                    tint = new Color32(237, 169, 55, 160);
                }
                texture = Graphics.IsHeadless ? null : Texture2D.LoadDefault(DefaultTexture.White);
            }
            if (!image.IsExplicitNull)
            {
                Sprite? sprite = chunk.RenderSprite(image.Res);
                texture = sprite?.Texture.Res;
                if (sprite is null || texture is null) { chunk.Dirty = true; continue; }
                uv = SpriteUV(sprite, texture);
                index = -1;
            }
            if (index >= 0)
            {
                var layout = _boundSet != null ? _boundSet.AtlasLayout : AtlasLayout;
                if (layout != null) index = layout.Resolve(index);
                if (index < 0 || index / _columns >= _rows) continue;
                int col = index % _columns, row = index / _columns;
                float du = texture is null ? 0 : .5f / texture.Width;
                float dv = texture is null ? 0 : .5f / texture.Height;
                uv = new((float)col / _columns + du, 1f - (float)(row + 1) / _rows + dv,
                    (float)(col + 1) / _columns - du, 1f - (float)row / _rows - dv);
            }
            else if (asset is not (Tile or GameObjectTile) && image.IsExplicitNull) continue;

            Float3 origin = default;
            if (_individual)
            {
                origin = Position(grid, x, y);
                origin.Y += (_origin + (data?.YSortOrigin ?? 0)) * _size.Y;
                origin.X = _batchRows ? 0 : origin.X + _size.X * .5f;
            }
            var group = (texture?.InstanceID ?? 0, origin);
            if (!_groups.TryGetValue(group, out int slot))
            {
                slot = _groups.Count;
                _groups.Add(group, slot);
                if (slot == chunk.Batches.Count) chunk.Batches.Add(new Batch());
                var batch = chunk.Batches[slot];
                batch.Texture = texture;
                batch.Origin = origin;
                batch.Count = batch.Written = 0;
                batch.Properties.Clear();
                if (texture is not null) batch.Properties.SetTexture("_MainTex", texture);
                if (_boundRenderer?.Properties is { } block) batch.Properties.ApplyOverride(block);
            }
            if (asset is AnimatedTile { FrameCount: > 1 })
                (chunk.AnimatedQuads ??= []).Add(new(slot, chunk.Batches[slot].Count * 4));
            chunk.Batches[slot].Count++;
            _quads.Add(new(x, y, uv, tint, data?.ExtraHeight ?? 0f, slot));
        }
        while (chunk.Batches.Count > _groups.Count)
        {
            chunk.Batches[^1].Mesh.Dispose();
            chunk.Batches.RemoveAt(chunk.Batches.Count - 1);
        }
        foreach (var batch in chunk.Batches)
        {
            var mesh = batch.Mesh;
            int n = batch.Count * 4;
            if (mesh.VertexCount == n) continue;
            mesh.AssignStreams(new Float3[n], new Float2[n], new Color32[n], new uint[batch.Count * 6]);
        }
        foreach (Quad quad in _quads)
        {
            var batch = chunk.Batches[quad.Batch];
            var mesh = batch.Mesh;
            int v = batch.Written++ * 4;
            int x = quad.X, y = quad.Y;
            Float3 extra = Float3.UnitY * (quad.ExtraHeight * _size.Y);
            var vertices = mesh.Vertices;
            vertices[v] = Position(grid, x, y) - batch.Origin;
            vertices[v + 1] = Position(grid, x + 1, y) - batch.Origin;
            vertices[v + 2] = Position(grid, x + 1, y + 1) - batch.Origin + extra;
            vertices[v + 3] = Position(grid, x, y + 1) - batch.Origin + extra;
            WriteUV(mesh.UV, v, quad.UV);
            var colors = mesh.Colors32;
            colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = quad.Color;
            var indices = mesh.Indices;
            int t = v / 4 * 6;
            indices[t] = (uint)v;
            indices[t + 1] = (uint)v + 1;
            indices[t + 2] = indices[t + 3] = (uint)v + 2;
            indices[t + 4] = (uint)v + 3;
            indices[t + 5] = (uint)v;
        }
        foreach (var batch in chunk.Batches)
        {
            var mesh = batch.Mesh;
            mesh.AssignStreams(mesh.Vertices, mesh.UV, mesh.Colors32, mesh.Indices);
            batch.Mesh.RecalculateBounds();
            batch.Upload = true;
        }
    }

    private static Float4 SpriteUV(Sprite sprite, Texture2D texture)
    {
        var rect = sprite.Rect;
        return new((float)rect.X / texture.Width, (float)rect.Y / texture.Height,
            (float)rect.MaxX / texture.Width, (float)rect.MaxY / texture.Height);
    }

    private static void WriteUV(Float2[] uv, int vertex, Float4 rect)
    {
        uv[vertex] = new(rect.X, rect.Y);
        uv[vertex + 1] = new(rect.Z, rect.Y);
        uv[vertex + 2] = new(rect.Z, rect.W);
        uv[vertex + 3] = new(rect.X, rect.W);
    }

    private Float3 Position(Grid? grid, int x, int y) => grid is not null
        ? grid.CellToLocal(x, y) : new Float3(x, y, 0);
}
