// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using XEngine.Runtime.RHI;
using XEngine.Runtime.Rendering.Shaders;

namespace XEngine.Runtime.Resources;

/// <summary>Game-thread queue for compiling material passes and priming compatible graphics pipelines.</summary>
public static class ShaderWarmup
{
    private readonly record struct Key(Guid MaterialId, Material? Material, Guid MeshId, Mesh? Mesh,
        bool Skinned, RenderTexture? Target, Scene? Owner);
    private readonly record struct Work(Key Key, int Pass, long Deadline);
    private static readonly Queue<Work> s_jobs = new();
    private static readonly HashSet<Key> s_pending = new();
    private static readonly WeakReference<RenderTexture> s_camera = new(null!);

    /// <summary>Pending material/mesh combinations. Submitted render-thread jobs may still be running.</summary>
    public static int PendingCount => s_pending.Count;

    /// <summary>Queue a material's passes. Supply a mesh to warm indexed PSOs, and a target for offscreen draws.
    /// Without a target, explicit requests use the swapchain. Call from the game thread.</summary>
    public static void Request(Material material, Mesh? mesh = null, RenderTexture? target = null, bool skinned = false)
    {
        ArgumentNullException.ThrowIfNull(material);
        Enqueue(new Key(default, material, default, mesh, skinned, target, null));
    }

    internal static void RecordCameraTarget(RenderTexture target) => s_camera.SetTarget(target);

    internal static void Collect(GameObject obj, Scene owner)
    {
        void Add(AssetRef<Material> material, AssetRef<Mesh> mesh = default, bool skinned = false)
        {
            if (material.IsExplicitNull) return;
            Enqueue(new Key(material.AssetID, material.ResWeak, mesh.AssetID, mesh.ResWeak, skinned, null, owner));
        }

        if (obj.GetComponent<MeshRenderer>() is { } renderer)
            foreach (var material in renderer.Materials) Add(material, renderer.Mesh);
        if (obj.GetComponent<SkinnedMeshRenderer>() is { } skin)
            foreach (var material in skin.Materials) Add(material, skin.SharedMesh, true);
        if (obj.GetComponent<SpriteRenderer>() is { } sprite) Add(sprite.Material);
        if (obj.GetComponent<ParticleSystem.ParticleSystemComponent>() is { } particles) Add(particles.Material);
    }

    private static void Enqueue(Key key)
    {
        if (Graphics.IsHeadless || AssetLoadingConfig.ShaderWarmupBudgetMilliseconds <= 0 ||
            s_pending.Count >= 2048 || !s_pending.Add(key)) return;
        s_jobs.Enqueue(new Work(key, 0, Environment.TickCount64 + 30000));
    }

    internal static void Clear()
    {
        s_jobs.Clear();
        s_pending.Clear();
        s_camera.SetTarget(null!);
    }

    internal static void Tick()
    {
        if (s_jobs.Count == 0) return;
        if (Graphics.IsHeadless || Graphics.IsDeviceLost) { Clear(); return; }
        double budget = AssetLoadingConfig.ShaderWarmupBudgetMilliseconds;
        if (budget <= 0) { Clear(); return; }
        long start = Stopwatch.GetTimestamp();
        // Poll at most once per item. Don't let a missing asset block a ready combination.
        int remaining = Math.Min(s_jobs.Count, 16);
        while (remaining-- > 0 && s_jobs.TryDequeue(out var job))
        {
            try
            {
                if (Advance(job)) break; // at most one non-interruptible shader pass per frame
            }
            catch (Exception ex)
            {
                s_pending.Remove(job.Key);
                Debug.LogWarning($"Shader warmup skipped: {ex.Message}");
                break;
            }
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= budget) break;
        }
    }

    private static bool Advance(Work job)
    {
        var key = job.Key;
        if (key.Owner is { IsDisposed: true } || key.Target is { IsDisposed: true } ||
            key.Mesh is { IsDisposed: true } || key.Material is { IsDisposed: true } ||
            Environment.TickCount64 > job.Deadline)
        {
            s_pending.Remove(key);
            return false;
        }
        var material = key.Material ?? AssetDatabase.GetCached(key.MaterialId) as Material;
        var mesh = key.Mesh ?? AssetDatabase.GetCached(key.MeshId) as Mesh;
        if (material == null || (key.MeshId != Guid.Empty && mesh == null) || material.Shader is not { } shader)
        {
            s_jobs.Enqueue(job);
            return false;
        }

        var passes = shader.PassArray;
        if (job.Pass < passes.Length) WarmPass(key, material, mesh, passes[job.Pass]);
        if (job.Pass + 1 < passes.Length) s_jobs.Enqueue(job with { Pass = job.Pass + 1 });
        else s_pending.Remove(key);
        return true;
    }

    private static void WarmPass(Key key, Material material, Mesh? mesh, ShaderPass pass)
    {
        // Keyword selection mutates the material, so warm a private snapshot.
        using var copy = new Material(material);
        if (mesh != null)
            copy.ApplyMeshKeywords(mesh, key.Skinned && mesh.HasBoneIndices && mesh.HasBoneWeights,
                mesh.HasBlendShapes, gpuInstancing: false);
        if (!pass.TryGetMaterialVariant(copy, out var variant) || variant == null ||
            mesh == null || Graphics.BackendDevice is not IPipelineWarmer) return;

        mesh.Upload();
        if (mesh.VertexArrayObject is not { } vao) return;
        var target = key.Target;
        if (key.Owner != null && s_camera.TryGetTarget(out var camera) && !camera.IsDisposed)
            target = camera;
        var pipeline = new PipelineWarmup(variant, vao, mesh.MeshTopology, pass.ResolveState(copy),
            mesh.IndexFormat == IndexFormat.UInt32, target?.frameBuffer);
        if (Graphics.Device is RenderThreadGraphicsDevice threaded) threaded.EnqueueWarmup(pipeline);
        else if (Graphics.Device != null) pipeline.Execute(Graphics.Device);
    }
}
