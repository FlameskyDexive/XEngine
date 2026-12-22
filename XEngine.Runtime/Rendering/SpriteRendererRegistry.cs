// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Retained 2D collect: Simple full-rect sprites submit instances, then one sort/batch pass emits
/// <see cref="SpriteBatchRenderable"/> draws. Tight meshes and Sliced/Tiled keep the legacy mesh path.
/// </summary>
public static class SpriteRendererRegistry
{
    private static readonly SpriteBatchCollector Collector = new();
    private static readonly Dictionary<int, SpriteRenderer> Renderers = new();
    private static readonly List<SpriteBatchRenderable> BatchRenderables = new();
    private static Mesh? s_quad;

    public static int LastInstanceCount { get; private set; }
    public static int LastBatchCount { get; private set; }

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
        Collector.Begin();
        Renderers.Clear();
        BatchRenderables.Clear();
        LastInstanceCount = 0;
        LastBatchCount = 0;
    }

    public static void BeginCollect()
    {
        Collector.Begin();
        Renderers.Clear();
    }

    public static bool TrySubmit(SpriteRenderer renderer, Camera camera)
    {
        if (renderer == null)
            return false;
        if (!UsesInstancedQuad(renderer))
            return false;

        Submit(renderer, camera);
        return true;
    }

    public static void Submit(SpriteRenderer renderer, Camera camera)
    {
        if (renderer == null)
            return;

        Sprite? sprite = renderer.Sprite.Res;
        if (sprite == null || sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0)
            return;

        RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(renderer, renderer.SortingLayer, renderer.SortingOrder);
        Material? resolvedMat = renderer.Material.Res ?? TryResolveDefaultMaterial();
        int materialId = resolvedMat?.InstanceID ?? 0;
        Texture2D? tex = sprite.Texture.Res;
        int atlasId = tex != null ? tex.InstanceID : 0;

        Float3 ownPos = renderer.Transform.Position;
        Float3 sortPos = sortKey.UseGroupSortPosition ? sortKey.GroupSortPosition : ownPos;
        float distance = ComputeSortDistance(camera, sortPos);
        float localDistance = sortKey.UseGroupSortPosition ? ComputeSortDistance(camera, ownPos) : distance;

        Renderers[renderer.InstanceID] = renderer;
        Collector.Add(new SpriteInstanceRecord(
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
            renderer.MaskInteraction));
    }

    public static void EndCollect(List<IRenderable>? renderables = null)
    {
        // When other non-instanced renderables exist in the scene (e.g., Spine skeletons, SpriteMasks,
        // Sliced sprites, Particles, Tilemaps), break instanced sprite batches across sorting keys and
        // depth planes so those renderables interleave accurately in RenderPipeline.SortRenderables.
        bool splitBySortOrder = renderables != null && renderables.Count > 0;
        Collector.SortAndBatch(splitBySortOrder);
        LastInstanceCount = Collector.InstanceCount;
        LastBatchCount = Collector.BatchCount;
        RenderStats.RecordSprites(
            LastInstanceCount,
            culled: 0,
            LastInstanceCount,
            LastBatchCount,
            LastBatchCount,
            uploadBytes: 0,
            atlasSwitches: 0);

        if (renderables == null || LastBatchCount == 0)
            return;

        IReadOnlyList<SpriteBatchRange> batches = Collector.Batches;
        SpriteInstanceRecord[] sorted = Collector.Sorted;
        for (int b = 0; b < batches.Count; b++)
        {
            SpriteBatchRange range = batches[b];
            Float3 sortPos = default;
            Material? material = null;
            int layerIndex = 0;
            uint renderingLayers = 0xFFu;
            RenderableSortKey batchSortKey = default;
            SpriteMaskInteraction batchMask = range.MaskInteraction;
            SpriteBatchRenderable batchRenderable;
            if (b == BatchRenderables.Count)
            {
                batchRenderable = new SpriteBatchRenderable(
                    range.MaterialId,
                    range.AtlasId,
                    new InstanceData[range.Count],
                    sortPos,
                    material,
                    layerIndex,
                    renderingLayers,
                    sortKey: batchSortKey,
                    maskInteraction: batchMask);
                BatchRenderables.Add(batchRenderable);
            }
            else
            {
                batchRenderable = BatchRenderables[b];
            }

            InstanceData[] instances = batchRenderable.Reset(
                range.MaterialId,
                range.AtlasId,
                range.Count,
                sortPos,
                material,
                layerIndex,
                renderingLayers,
                batchSortKey,
                batchMask);
            batchRenderable.Properties.Clear();
            Texture2D? batchTexture = null;
            Sprite? firstSprite = null;
            for (int i = 0; i < range.Count; i++)
            {
                SpriteInstanceRecord rec = sorted[range.Start + i];
                if (!Renderers.TryGetValue(rec.RendererId, out SpriteRenderer? spriteRenderer) || spriteRenderer == null)
                    continue;

                instances[i] = new InstanceData(
                    BuildInstanceMatrix(spriteRenderer),
                    spriteRenderer.Color,
                    BuildInstanceUvRect(spriteRenderer));
                if (i == 0)
                {
                    sortPos = spriteRenderer.Transform.Position;
                    material = spriteRenderer.Material.Res ?? TryResolveDefaultMaterial();
                    layerIndex = spriteRenderer.GameObject.LayerIndex;
                    renderingLayers = spriteRenderer.RenderingLayers.Mask;
                    firstSprite = spriteRenderer.Sprite.Res;
                    batchTexture = firstSprite?.Texture.Res;
                    batchSortKey = SpriteSorting.ResolveSortKey(spriteRenderer, spriteRenderer.SortingLayer, spriteRenderer.SortingOrder);
                }
            }

            if (batchTexture != null)
                batchRenderable.Properties.SetTexture("_MainTex", batchTexture);
            if (firstSprite != null && firstSprite.SecondaryTextures.Count > 0)
            {
                foreach (var key in firstSprite.SecondaryTextures.Keys)
                {
                    Texture2D? secondary = CollectionsMarshal.GetValueRefOrNullRef(firstSprite.SecondaryTextures, key).Res;
                    if (secondary != null)
                        batchRenderable.Properties.SetTexture(key, secondary);
                }
            }

            batchRenderable.Reset(
                range.MaterialId,
                range.AtlasId,
                range.Count,
                sortPos,
                material,
                layerIndex,
                renderingLayers,
                batchSortKey,
                batchMask);
            batchRenderable.RecalculateBounds();
            renderables.Add(batchRenderable);
        }
    }

    internal static bool UsesInstancedQuad(SpriteRenderer renderer)
    {
        if (renderer.DrawMode != SpriteDrawMode.Simple)
            return false;
        if (renderer.HasPropertyBlock())
            return false;
        Sprite? sprite = renderer.Sprite.Res;
        if (sprite == null || sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0)
            return false;
        int n = sprite.Vertices.Length;
        if (n != 0 && n != 4)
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

    private static Float4 BuildInstanceUvRect(SpriteRenderer renderer)
    {
        Sprite? sprite = renderer.Sprite.Res;
        Texture2D? tex = sprite?.Texture.Res;
        float u0 = 0f, v0 = 0f, u1 = 1f, v1 = 1f;
        if (sprite != null && tex != null && tex.Width > 0 && tex.Height > 0)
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

    private static Float4x4 BuildInstanceMatrix(SpriteRenderer renderer)
    {
        Sprite? sprite = renderer.Sprite.Res;
        float ppu = sprite != null && sprite.PixelsPerUnit > 0f ? sprite.PixelsPerUnit : 100f;
        float w = sprite != null ? sprite.Rect.Width / ppu : 1f;
        float h = sprite != null ? sprite.Rect.Height / ppu : 1f;
        if (renderer.Size.X > 0f) w = renderer.Size.X;
        if (renderer.Size.Y > 0f) h = renderer.Size.Y;
        Float2 pivot = sprite != null ? sprite.Pivot : new Float2(0.5f, 0.5f);

        Float4x4 world = renderer.Transform.LocalToWorldMatrix;
        world *= Float4x4.CreateTranslation(new Float3((0.5f - pivot.X) * w, (0.5f - pivot.Y) * h, 0f));
        world *= Float4x4.CreateScale(new Float3(w, h, 1f));
        return world;
    }
}
