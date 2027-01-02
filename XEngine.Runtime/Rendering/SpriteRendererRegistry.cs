// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Retained 2D collect: Simple full-rect sprites submit instances, then one sort/batch pass emits
/// <see cref="SpriteBatchRenderable"/> draws. Tight meshes and Sliced/Tiled keep the legacy mesh path.
/// </summary>
public static class SpriteRendererRegistry
{
    private readonly record struct Submission(SpriteRenderer Renderer, Sprite Sprite, Texture2D Texture,
        Material? Material, RenderableSortKey SortKey);

    // A render-collect callback can trigger a nested camera or preview. Keep its sorted
    // records separate until it returns and reuse one scratch buffer per nesting level.
    private sealed class Collection(Collection? parent)
    {
        internal readonly SpriteBatchCollector Collector = new();
        internal readonly List<Submission> Renderers = new();
        internal readonly Collection? Parent = parent;
        internal Collection? Nested;
        internal bool Active;
    }

    [System.ThreadStatic] private static Collection? s_current;
    private static Collection Current => s_current ??= new Collection(null);

    internal readonly ref struct CollectionScope
    {
        public CollectionScope()
        {
            var state = Current;
            if (state.Active) s_current = state.Nested ??= new Collection(state);
            BeginCollect();
        }

        public void Dispose()
        {
            var state = Current;
            state.Active = false;
            state.Renderers.Clear();
            s_current = state.Parent ?? state;
        }
    }

    // A camera list may still be waiting to draw when GI collects a second offscreen list.
    // Keep proxies with their output list and let short-lived camera lists be collected.
    private sealed class BatchPool
    {
        internal readonly List<SpriteBatchRenderable> Batches = new();
        internal int Used;
    }
    private static readonly ConditionalWeakTable<List<IRenderable>, BatchPool> Pools = new();
    private static Mesh? s_quad;

    public static int LastInstanceCount => Current.Collector.InstanceCount;
    public static int LastBatchCount => Current.Collector.BatchCount;
    public static int LastAtlasSwitches => Current.Collector.AtlasSwitches;
    public static SpriteBatchBreaks LastBreaks => Current.Collector.Breaks;

    public static Mesh SharedQuad
    {
        get
        {
            if (s_quad == null)
            {
                s_quad = new Mesh();
                s_quad.Vertices =
                [
                    new Float3(-0.5f, -0.5f, 0f),
                    new Float3(0.5f, -0.5f, 0f),
                    new Float3(0.5f, 0.5f, 0f),
                    new Float3(-0.5f, 0.5f, 0f),
                ];
                s_quad.UV =
                [
                    new Float2(0f, 0f),
                    new Float2(1f, 0f),
                    new Float2(1f, 1f),
                    new Float2(0f, 1f),
                ];
                s_quad.Normals =
                [
                    new Float3(0f, 0f, -1f),
                    new Float3(0f, 0f, -1f),
                    new Float3(0f, 0f, -1f),
                    new Float3(0f, 0f, -1f),
                ];
                s_quad.Colors32 =
                [
                    new Color32(255, 255, 255, 255),
                    new Color32(255, 255, 255, 255),
                    new Color32(255, 255, 255, 255),
                    new Color32(255, 255, 255, 255),
                ];
                s_quad.Indices = [0, 1, 2, 2, 3, 0];
                s_quad.RecalculateBounds();
            }

            return s_quad;
        }
    }

    public static void ResetForTests()
    {
        s_current = null;
        Pools.Clear();
    }

    public static void BeginCollect()
    {
        var state = Current;
        state.Active = true;
        state.Collector.Begin();
        state.Renderers.Clear();
    }

    public static bool TrySubmit(SpriteRenderer renderer, Camera camera)
    {
        if (renderer == null)
            return false;
        Sprite? sprite = renderer.RenderSprite;
        if (!UsesInstancedQuad(renderer, sprite))
            return false;

        Submit(renderer, camera, sprite!);
        return true;
    }

    public static void Submit(SpriteRenderer renderer, Camera camera)
    {
        if (renderer == null)
            return;

        Sprite? sprite = renderer.RenderSprite;
        if (sprite is not { IsDisposed: false } || sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0)
            return;

        Submit(renderer, camera, sprite);
    }

    private static void Submit(SpriteRenderer renderer, Camera camera, Sprite sprite)
    {
        RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(renderer, renderer.SortingLayer, renderer.SortingOrder);
        Material? resolvedMat = renderer.Material.IsExplicitNull ? TryResolveDefaultMaterial() : renderer.Material.Res;
        if (!renderer.Material.IsExplicitNull && resolvedMat == null) return;
        int materialId = resolvedMat?.InstanceID ?? 0;
        Texture2D? tex = sprite.Texture.Res;
        if (tex is not { IsDisposed: false }) return;
        int atlasId = tex.InstanceID;

        Float3 ownPos = renderer.Transform.Position;
        Float3 sortPos = sortKey.UseGroupSortPosition ? sortKey.GroupSortPosition : ownPos;
        float distance = ComputeSortDistance(camera, sortPos);
        float localDistance = sortKey.UseGroupSortPosition ? ComputeSortDistance(camera, ownPos) : distance;

        var state = Current;
        int sourceIndex = state.Renderers.Count;
        state.Renderers.Add(new(renderer, sprite, tex, resolvedMat, sortKey));
        state.Collector.Add(new SpriteInstanceRecord(
            renderer.InstanceID,
            sortKey.SortingLayerOrder,
            sortKey.SortingOrder,
            distance,
            materialId,
            atlasId,
            sortKey.SortingGroupId,
            sortKey.LocalSortingLayerOrder,
            sortKey.LocalSortingOrder,
            localDistance,
            renderer.MaskInteraction,
            renderer.GameObject.LayerIndex,
            renderer.RenderingLayers.Mask)
        {
            SourceIndex = sourceIndex,
            SecondaryTextures = sprite.SecondaryTextures.Count > 0 ? sprite.SecondaryTextures : null
        });
    }

    public static void EndCollect(List<IRenderable>? renderables = null)
    {
        // When other non-instanced renderables exist in the scene (e.g., Spine skeletons, SpriteMasks,
        // Sliced sprites, Particles, Tilemaps), break instanced sprite batches across sorting keys and
        // depth planes so those renderables interleave accurately in RenderPipeline.SortRenderables.
        bool splitBySortOrder = renderables != null && renderables.Count > 0;
        var state = Current;
        var collector = state.Collector;
        var renderers = state.Renderers;
        collector.SortAndBatch(splitBySortOrder);
        state.Active = false;
        RenderStats.RecordSpriteCollection(collector.InstanceCount, collector.BatchCount, collector.AtlasSwitches, collector.Breaks);
        if (renderables is null)
        {
            renderers.Clear();
            return;
        }
        if (!Pools.TryGetValue(renderables, out var pool))
        {
            if (collector.BatchCount == 0) return;
            pool = new BatchPool();
            Pools.Add(renderables, pool);
        }

        // Additive scenes append to the same camera list. Do not overwrite a proxy
        // still referenced by an earlier scene's entry.
        var proxies = pool.Batches;
        int used = 0;
        for (int i = 0; i < renderables.Count && used < pool.Used; ++i)
            if (ReferenceEquals(renderables[i], proxies[used])) ++used;

        var sorted = collector.Sorted;
        var batches = collector.Batches;
        for (int b = 0; b < collector.BatchCount; ++b)
        {
            var range = batches[b];
            ref readonly var record = ref sorted[range.Start];
            var first = renderers[record.SourceIndex];
            Float3 sortPos = first.Renderer.Transform.Position;
            if (used == proxies.Count)
            {
                proxies.Add(new SpriteBatchRenderable(range.MaterialId, range.AtlasId,
                    System.Array.Empty<InstanceData>(), sortPos, first.Material, record.LayerIndex,
                    record.RenderingLayerMask, sortKey: first.SortKey, maskInteraction: range.MaskInteraction));
            }

            var batch = proxies[used++];
            var instances = batch.Reset(range.MaterialId, range.AtlasId, range.Count,
                sortPos, first.Material, record.LayerIndex, record.RenderingLayerMask,
                first.SortKey, range.MaskInteraction);
            batch.Properties.Clear();
            batch.Properties.SetTexture("_MainTex", first.Texture);
            if (record.SecondaryTextures is { } textures)
                foreach (var entry in textures)
                    batch.Properties.SetTexture(entry.Key, entry.Value);
            SpriteRenderer.BindLitMaps(batch.Properties, first.Material);

            for (int i = 0; i < range.Count; i++)
            {
                var item = renderers[sorted[range.Start + i].SourceIndex];
                var renderer = item.Renderer;
                instances[i] = new InstanceData(
                    BuildInstanceMatrix(renderer, item.Sprite), renderer.Color,
                    BuildInstanceUvRect(renderer, item.Sprite, item.Texture));
            }
            batch.RecalculateBounds();
            renderables.Add(batch);
        }
        for (int i = used; i < pool.Used; i++)
            proxies[i].ReleaseBindings();
        pool.Used = used;
        renderers.Clear();
    }

    internal static bool UsesInstancedQuad(SpriteRenderer renderer) =>
        UsesInstancedQuad(renderer, renderer.RenderSprite);

    private static bool UsesInstancedQuad(SpriteRenderer renderer, Sprite? sprite)
    {
        if (renderer.DrawMode != SpriteDrawMode.Simple || renderer.PreparedSkin != null)
            return false;
        if (renderer.HasPropertyBlock())
            return false;
        if (sprite is not { IsDisposed: false } || sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0)
            return false;
        if (!SpriteAtlas.IsFullRect(sprite))
            return false;

        Material? customMat = renderer.Material.Res;
        if (customMat != null)
        {
            Shader? shader = customMat.Shader;
            if (shader == null || !ShaderSupportsGpuInstancing(shader))
                return false;
        }
        return true;
    }

    private static float ComputeSortDistance(Camera? camera, Float3 pos)
    {
        if (camera == null)
            return 0f;

        Float3 cam = camera.Transform.Position;
        Camera.TransparencySortMode effectiveMode = camera.TransparencySort == Camera.TransparencySortMode.Default
            ? (camera.IsOrthographic ? Camera.TransparencySortMode.Orthographic : Camera.TransparencySortMode.Perspective)
            : camera.TransparencySort;

        if (effectiveMode == Camera.TransparencySortMode.Orthographic)
        {
            Float3 fwd = camera.Transform.Forward;
            return (pos.X - cam.X) * fwd.X + (pos.Y - cam.Y) * fwd.Y + (pos.Z - cam.Z) * fwd.Z;
        }
        if (effectiveMode == Camera.TransparencySortMode.CustomAxis)
        {
            Float3 axis = camera.TransparencySortAxis;
            return pos.X * axis.X + pos.Y * axis.Y + pos.Z * axis.Z;
        }

        float dx = pos.X - cam.X;
        float dy = pos.Y - cam.Y;
        float dz = pos.Z - cam.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    private static bool ShaderSupportsGpuInstancing(Shader shader) =>
        shader.SupportsKeyword("GPU_INSTANCING");

    private static Material? TryResolveDefaultMaterial()
    {
        if (Graphics.Device == null)
            return null;
        return SpriteRenderer.ResolveDefaultMaterial();
    }

    private static Float4 BuildInstanceUvRect(SpriteRenderer renderer, Sprite sprite, Texture2D tex)
    {
        float u0 = 0f, v0 = 0f, u1 = 1f, v1 = 1f;
        if (tex.Width > 0 && tex.Height > 0)
        {
            u0 = sprite.Rect.X / (float)tex.Width;
            v0 = sprite.Rect.Y / (float)tex.Height;
            u1 = sprite.Rect.MaxX / (float)tex.Width;
            v1 = sprite.Rect.MaxY / (float)tex.Height;
        }
        if (renderer.FlipX) (u0, u1) = (u1, u0);
        if (renderer.FlipY) (v0, v1) = (v1, v0);
        return new Float4(u0, v0, u1 - u0, v1 - v0);
    }

    private static Float4x4 BuildInstanceMatrix(SpriteRenderer renderer, Sprite sprite)
    {
        Float2 size = renderer.GetDrawSize(sprite);
        float w = size.X, h = size.Y;
        Float2 pivot = sprite.Pivot;

        Float4x4 world = renderer.Transform.LocalToWorldMatrix;
        world *= Float4x4.CreateTranslation(new Float3((0.5f - pivot.X) * w, (0.5f - pivot.Y) * h, 0f));
        world *= Float4x4.CreateScale(new Float3(w, h, 1f));
        return world;
    }
}
