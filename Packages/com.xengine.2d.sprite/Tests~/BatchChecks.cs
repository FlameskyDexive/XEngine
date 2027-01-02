// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.TwoD.AtlasChecks;
using Sprite = global::XEngine.Runtime.Resources.Sprite;

/// <summary>Run on the editor thread with a graphics device, outside camera collection.</summary>
public static class BatchChecks
{
    public static string Metrics { get; private set; } = "";
    public static void Run(Sprite[] imported, Action pack)
    {
        const int count = 1000;
        using var view = new GameObject("Sprite collect probe");
        var camera = view.AddComponent<Camera>();
        camera.TransparencySort = Camera.TransparencySortMode.Orthographic;
        using var page = new Texture2D(64, 64);
        var textures = new Texture2D[16];
        var singles = new Sprite[16];
        var packed = new Sprite[16];
        var actors = new SpriteRenderer[count];
        var output = new List<IRenderable>(count);
        try
        {
            for (int i = 0; i < singles.Length; ++i)
            {
                textures[i] = new Texture2D(16, 16);
                singles[i] = Sprite.CreateFullTexture(textures[i]);
                packed[i] = Sprite.Create(page, new((i % 4) * 16, (i / 4) * 16, 16, 16), new(.5f, .5f));
            }
            for (int i = 0; i < count; ++i)
            {
                actors[i] = new GameObject("Sprite").AddComponent<SpriteRenderer>();
                actors[i].SortingOrder = i;
            }

            CheckBindings(actors[0], actors[1], packed, textures, camera, output);
            CheckSortedRuns();
            CheckGroups(singles, camera, output);
            CheckScenes(singles, camera);
            // Change only the catalog. Both runs use the same GUID-backed sources and actors.
            Measure(imported, count);
            pack();
            Measure(imported, 1);
            CheckFallbacks(actors[0], imported[0], camera, output);

            void Collect(Sprite[] frames, int frame)
            {
                output.Clear();
                SpriteRendererRegistry.BeginCollect();
                for (int i = 0; i < actors.Length; ++i)
                {
                    var renderer = actors[i];
                    renderer.Sprite = frames[(i + frame) & 15];
                    if (!SpriteRendererRegistry.TrySubmit(renderer, camera))
                        throw new InvalidOperationException("Simple sprite rejected");
                }
                SpriteRendererRegistry.EndCollect(output);
            }

            void Measure(Sprite[] frames, int batches)
            {
                const int iterations = 10_000;
                for (int i = 0; i < 128; ++i) Collect(frames, i);
                bool ownFrame = !RenderStats.IsFrameActive;
                if (ownFrame) RenderStats.BeginFrame();
                try { Collect(frames, 0); }
                finally { if (ownFrame) RenderStats.EndFrame(); }
                Require(output.Count == batches && SpriteRendererRegistry.LastInstanceCount == count &&
                    SpriteRendererRegistry.LastAtlasSwitches == batches - 1 &&
                    SpriteRendererRegistry.LastBreaks.Texture == batches - 1, "batch and switch count");
                if (ownFrame)
                    Require(RenderStats.Last.SpriteBatches == batches && RenderStats.Last.SpriteDraws == 0 &&
                        RenderStats.Last.SpriteAtlasSwitches == batches - 1 && RenderStats.Last.SpriteDrawTextureSwitches == 0,
                        "collection must not report encoded draws");
                long start = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int frame = 0; frame < iterations; ++frame) Collect(frames, frame);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / iterations;
                Metrics += $" {count} sprites, {batches} batches, {batches - 1} switches, {ms:F3} ms/frame, {bytes} B / {iterations} frames.";
                Require(bytes == 0, $"steady-state collection allocated {bytes} bytes");
            }
        }
        finally
        {
            SpriteRendererRegistry.ResetForTests();
            for (int i = 0; i < actors.Length; ++i) actors[i]?.GameObject.Dispose();
            for (int i = 0; i < textures.Length; ++i)
            {
                packed[i]?.Dispose();
                singles[i]?.Dispose();
                textures[i]?.Dispose();
            }
        }
    }

    private static void CheckFallbacks(SpriteRenderer renderer, Sprite sprite, Camera camera, List<IRenderable> output)
    {
        var lights = new List<IRenderableLight>();
        renderer.Sprite = sprite;
        void Collect()
        {
            output.Clear();
            renderer.OnRenderCollect(camera, output, lights);
        }
        void CheckSource()
        {
            Collect();
            Require(output.Count == 1 && renderer.DisplayedSprite == sprite, "fallback must keep the source");
            output[0].GetRenderingData(default, out var props, out _, out _, out _);
            Require(props.GetTexture("_MainTex") == sprite.Texture.Res, "fallback sampled an atlas");
        }
        foreach (var mode in new[] { SpriteDrawMode.Sliced, SpriteDrawMode.Tiled })
        {
            renderer.DrawMode = mode;
            renderer.Size = new Float2(.12f, .12f);
            CheckSource();
            for (int i = 0; i < 128; ++i) Collect();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; ++i) Collect();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Require(bytes == 0, $"{mode} fallback allocated {bytes} B");
        }
        renderer.DrawMode = SpriteDrawMode.Simple;
        var block = new MaterialPropertyBlock();
        block.SetFloat("_TestOverride", 1);
        renderer.SetPropertyBlock(block);
        CheckSource();
        renderer.SetPropertyBlock(null);
    }

    private static void CheckBindings(SpriteRenderer a, SpriteRenderer b, Sprite[] sprites,
        Texture2D[] textures, Camera camera, List<IRenderable> output)
    {
        a.Sprite = sprites[0];
        b.Sprite = sprites[1];
        var left = sprites[0].SecondaryTextures;
        var right = sprites[1].SecondaryTextures;
        left["_NormalMap"] = textures[0];
        left["_MaskMap"] = textures[2];
        right["_MaskMap"] = textures[2];
        right["_NormalMap"] = textures[1];
        void Collect()
        {
            output.Clear();
            SpriteRendererRegistry.BeginCollect();
            SpriteRendererRegistry.Submit(b, camera);
            SpriteRendererRegistry.Submit(a, camera);
            SpriteRendererRegistry.EndCollect(output);
        }
        Collect();
        Require(output.Count == 2 && SpriteRendererRegistry.LastBreaks.SecondaryTextures == 1 &&
            SpriteRendererRegistry.LastAtlasSwitches == 0, "same page, different normal maps");
        for (int i = 0; i < 2; ++i)
        {
            output[i].GetRenderingData(default, out var properties, out _, out _, out _);
            Require(ReferenceEquals(properties.GetTexture("_NormalMap"), textures[i]), "wrong secondary binding or order");
        }
        right["_NormalMap"] = textures[0];
        Collect();
        Require(output.Count == 1, "equivalent bindings in a different insertion order");
        right.Remove("_MaskMap");
        Collect();
        Require(output.Count == 2, "missing map must break a batch");
        right["_Detail"] = textures[2];
        Collect();
        Require(output.Count == 2, "texture slot name must match");
        right.Clear();
        left.Clear();
        using (var material = SpriteRenderer.DefaultSpriteMaterial.Clone())
        {
            b.Material = material;
            Collect();
            Require(output.Count == 2 && SpriteRendererRegistry.LastBreaks.Material == 1 &&
                ReferenceEquals(output[1].GetMaterial(), material), "different material instance");
            b.Material = default;
        }
        b.GameObject.LayerIndex = 1;
        Collect();
        Require(output.Count == 2 && SpriteRendererRegistry.LastBreaks.Layer == 1, "object layer");
        b.GameObject.LayerIndex = 0;
        b.RenderingLayers = RenderingLayerMask.FromIndex(1);
        Collect();
        Require(output.Count == 2 && SpriteRendererRegistry.LastBreaks.RenderingLayers == 1, "lighting layers");
        b.RenderingLayers = RenderingLayerMask.Everything;
        b.MaskInteraction = SpriteMaskInteraction.VisibleInsideMask;
        Collect();
        Require(output.Count == 2 && SpriteRendererRegistry.LastBreaks.Mask == 1, "stencil mask");
        b.MaskInteraction = SpriteMaskInteraction.None;
        Collect();
        output[0].GetRenderingData(default, out var cleared, out _, out _, out _);
        Require(output.Count == 1 && cleared.GetTexture("_NormalMap") is null, "no stale normal binding");
        SpriteRendererRegistry.BeginCollect();
        SpriteRendererRegistry.Submit(a, camera);
        SpriteRendererRegistry.EndCollect(output);
        Require(output.Count == 2 && !ReferenceEquals(output[0], output[1]) &&
            ((SpriteBatchRenderable)output[0]).InstanceCount == 2, "additive scenes retain independent proxies");

        var offscreen = new List<IRenderable>();
        SpriteRendererRegistry.BeginCollect();
        SpriteRendererRegistry.Submit(b, camera);
        SpriteRendererRegistry.EndCollect(offscreen);
        Require(offscreen.Count == 1 && !ReferenceEquals(output[0], offscreen[0]) &&
            output[0].GetInstanceCount() == 2 && output[1].GetInstanceCount() == 1,
            "offscreen collect cannot overwrite or release pending camera batches");
        var first = output[0];
        var second = output[1];
        output.Clear();
        SpriteRendererRegistry.BeginCollect();
        SpriteRendererRegistry.Submit(a, camera);
        SpriteRendererRegistry.EndCollect(output);
        Require(output.Count == 1 && ReferenceEquals(output[0], first) && first.GetInstanceCount() == 1 &&
            second.GetInstanceCount() == 0 && offscreen[0].GetInstanceCount() == 1, "pooled list reuse and shrink");
    }

    private static void CheckGroups(Sprite[] sprites, Camera camera, List<IRenderable> output)
    {
        using var parent = new GameObject("Group");
        using var child = new GameObject("Child");
        child.SetParent(parent);
        var group = parent.AddComponent<SortingGroup>();
        group.SortingOrder = 6;
        var a = parent.AddComponent<SpriteRenderer>();
        var b = child.AddComponent<SpriteRenderer>();
        a.Sprite = sprites[0];
        b.Sprite = sprites[1];
        a.SortingOrder = 1;
        b.SortingOrder = -1;
        var nested = child.AddComponent<SortingGroup>();
        nested.SortingOrder = 9;
        void Collect()
        {
            output.Clear();
            SpriteRendererRegistry.BeginCollect();
            SpriteRendererRegistry.Submit(a, camera);
            SpriteRendererRegistry.Submit(b, camera);
            SpriteRendererRegistry.EndCollect(output);
        }
        Collect();
        Require(output.Count == 2 && output[0].GetSortKey().SortingGroupId == group.InstanceID &&
            output[1].GetSortKey().SortingGroupId == nested.InstanceID, "nearest active group");
        nested.Enabled = false;
        for (int i = 0; i < 128; ++i) Collect();
        Require(output.Count == 2 && output[0].GetSortKey().SortingGroupId == group.InstanceID &&
            output[0].GetSortKey().LocalSortingOrder == -1 && output[1].GetSortKey().LocalSortingOrder == 1,
            "disabled child group falls back to parent, retaining local sort order");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; ++i) Collect();
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "sorting group lookup or sorting allocated");
        camera.TransparencySort = Camera.TransparencySortMode.CustomAxis;
        camera.TransparencySortAxis = Float3.UnitY;
        b.SortingOrder = a.SortingOrder;
        b.Transform.Position = Float3.UnitY;
        Collect();
        Require(output.Count == 2 &&
            output[0].GetPosition().Y == 1f && output[1].GetPosition().Y == 0f, "group local Y sort");
        camera.TransparencySort = Camera.TransparencySortMode.Orthographic;
        camera.TransparencySortAxis = Float3.UnitZ;
    }

    private static void CheckScenes(Sprite[] sprites, Camera camera)
    {
        // Exercise the camera's actual managed-scene path without changing the user's loaded scenes.
        var collect = typeof(RenderPipeline).GetMethod("CollectManagedScenes", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Action<List<Scene>, Camera, List<IRenderable>, List<IRenderableLight>>>();
        using var first = new Scene();
        using var second = new Scene();
        var scenes = new List<Scene> { first, second };
        var output = new List<IRenderable>();
        var preview = new List<IRenderable>();
        var lights = new List<IRenderableLight>();
        SpriteRenderer Add(Scene scene, Sprite sprite, int order)
        {
            var actor = new GameObject("Sprite");
            actor.Transform.Position = camera.Transform.Position + camera.Transform.Forward * 5f;
            var renderer = actor.AddComponent<SpriteRenderer>();
            renderer.Sprite = sprite;
            renderer.SortingOrder = order;
            scene.Add(actor);
            return renderer;
        }
        Add(first, sprites[0], 0);
        Add(first, sprites[0], 2);
        var middle = Add(second, sprites[1], 1);
        first.Enable();
        second.Enable();
        void NestedPreview(Scene scene, Camera view, List<IRenderable> _)
        {
            if (ReferenceEquals(scene, first))
                second.CollectRenderables(view, preview, new List<IRenderableLight>(), includeOffscreen: true);
        }
        RenderPipeline.OnCollectAdditionalRenderables += NestedPreview;
        try { collect(scenes, camera, output, lights); }
        finally { RenderPipeline.OnCollectAdditionalRenderables -= NestedPreview; }
        Require(output.Count == 3 && output[0].GetSortKey().SortingOrder == 0 &&
            output[1].GetSortKey().SortingOrder == 1 && output[2].GetSortKey().SortingOrder == 2 &&
            SpriteRendererRegistry.LastAtlasSwitches == 2, "a later scene must interleave transparent sprites");
        Require(preview.Count == 1 && !ReferenceEquals(output[1], preview[0]) &&
            preview[0].GetSortKey().SortingOrder == 1, "nested preview must preserve the outer collect");
        output.Clear();
        middle.Sprite = sprites[0];
        collect(scenes, camera, output, lights);
        Require(output.Count == 1 && output[0].GetInstanceCount() == 3, "compatible scenes share a batch");
    }

    private static void CheckSortedRuns()
    {
        var collector = new SpriteBatchCollector();
        collector.Begin();
        collector.Add(new(3, 0, 0, 1, 2, 10));
        collector.Add(new(2, 0, 0, 2, 1, 20));
        collector.Add(new(1, 0, 0, 3, 1, 10));
        collector.SortAndBatch();
        Require(collector.Sorted[0].RendererId == 1 && collector.Sorted[2].RendererId == 3 &&
            collector.BatchCount == 3 && collector.AtlasSwitches == 2 && collector.Breaks.Texture == 1 &&
            collector.Breaks.Material == 1, "painter order and independent page counter");
        collector.Begin();
        collector.Add(new(1, 0, 0, 1, 1, 10, sortingGroupId: 2, localDistance: 1));
        collector.Add(new(2, 0, 0, 1, 1, 10, sortingGroupId: 2, localDistance: 2));
        collector.SortAndBatch(splitBySortOrder: true);
        Require(collector.Sorted[0].RendererId == 2 && collector.Breaks.Sorting == 1, "mixed group depth");
        collector.Begin();
        collector.SortAndBatch();
        Require(collector.BatchCount == 0 && collector.AtlasSwitches == 0, "empty scene");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
