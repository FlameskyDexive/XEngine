using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>
/// Spawns pooled, fading afterimage snapshots of a <see cref="SkeletonRenderer"/> (spine-unity 3.8
/// <c>SkeletonGhost</c> parity; powers dash &amp; combo afterimage trails).
/// Zero steady-state allocations after pool warmup.
/// </summary>
[AddComponentMenu("Spine 3.8/Skeleton Ghost")]
public sealed class SkeletonGhost : MonoBehaviour
{
    public bool GhostingEnabled = true;
    public float SpawnInterval = 1f / 30f;
    public int MaximumGhosts = 10;
    public Color Color = new(0.35f, 0.8f, 1f, 0.65f);
    public float FadeOutDuration = 0.25f;
    public float TextureFade = 0f;
    public bool Additive = false;
    public int SortingOrderOffset = -1;

    private sealed class GhostEntry
    {
        public bool Active;
        public float Elapsed;
        public float Duration;
        public Float4x4 WorldMatrix;
        public int SortingLayer;
        public int SortingOrder;
        public int BatchCount;
        public readonly List<Mesh> Meshes = [];
        public readonly List<Texture2D?> Textures = [];
        public readonly List<PropertyState> Props = [];
    }

    [NonSerialized] private SkeletonRenderer? _renderer;
    [NonSerialized] private readonly List<GhostEntry> _pool = [];
    [NonSerialized] private int _poolCursor;
    [NonSerialized] private float _spawnTimer;
    [NonSerialized] private Material? _ghostMaterial;

    public int ActiveGhostCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _pool.Count; i++)
                if (_pool[i].Active) count++;
            return count;
        }
    }

    public override void OnEnable()
    {
        _renderer = GameObject?.GetComponent<SkeletonRenderer>();
        _spawnTimer = 0f;
    }

    public override void LateUpdate()
    {
        float dt = Time.DeltaTime;
        TickGhosts(dt);
    }

    /// <summary>Advances ghost fade timers and spawns a new snapshot when <see cref="SpawnInterval"/> elapses.</summary>
    public void TickGhosts(float deltaTime)
    {
        for (int i = 0; i < _pool.Count; i++)
        {
            GhostEntry entry = _pool[i];
            if (!entry.Active)
                continue;
            entry.Elapsed += deltaTime;
            if (entry.Elapsed >= entry.Duration)
                entry.Active = false;
        }

        if (!GhostingEnabled || MaximumGhosts <= 0)
            return;

        _renderer ??= GameObject?.GetComponent<SkeletonRenderer>();
        if (_renderer == null || _renderer.MeshBatchCount == 0)
            return;

        _spawnTimer += deltaTime;
        if (_spawnTimer >= MathF.Max(0.0001f, SpawnInterval))
        {
            _spawnTimer = 0f;
            SpawnSnapshot();
        }
    }

    /// <summary>Captures an immediate snapshot of the current skeleton pose into the next pool slot.</summary>
    public void SpawnSnapshot()
    {
        _renderer ??= GameObject?.GetComponent<SkeletonRenderer>();
        if (_renderer == null || MaximumGhosts <= 0)
            return;

        int batchCount = _renderer.MeshBatchCount;
        if (batchCount <= 0)
            return;

        EnsurePoolCapacity(MaximumGhosts);
        GhostEntry slot = _pool[_poolCursor % _pool.Count];
        _poolCursor = (_poolCursor + 1) % _pool.Count;

        slot.Active = true;
        slot.Elapsed = 0f;
        slot.Duration = MathF.Max(0.01f, FadeOutDuration);
        slot.WorldMatrix = Transform.LocalToWorldMatrix;
        slot.SortingLayer = _renderer.SortingLayer;
        slot.SortingOrder = _renderer.SortingOrder + SortingOrderOffset;
        slot.BatchCount = batchCount;

        while (slot.Meshes.Count < batchCount)
        {
            slot.Meshes.Add(new Mesh());
            slot.Textures.Add(null);
            slot.Props.Add(new PropertyState());
        }

        for (int i = 0; i < batchCount; i++)
        {
            Mesh? src = _renderer.GetBatchMesh(i);
            if (src == null)
                continue;

            Mesh dst = slot.Meshes[i];
            dst.AssignStreams(src.Vertices, src.UV, src.Colors32, src.Indices);
            dst.RecalculateBounds();
            if (Graphics.Device != null)
                dst.Upload();

            slot.Textures[i] = _renderer.GetBatchTexture(i);
        }
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        if (_pool.Count == 0)
            return;

        Material mat = ResolveGhostMaterial();
        int layer = GameObject.LayerIndex;
        uint renderMask = _renderer != null ? _renderer.RenderingLayers.Mask : RenderingLayerMask.Everything.Mask;
        SpriteMaskInteraction maskInteraction = _renderer != null ? _renderer.MaskInteraction : SpriteMaskInteraction.None;

        for (int i = 0; i < _pool.Count; i++)
        {
            GhostEntry entry = _pool[i];
            if (!entry.Active || entry.BatchCount <= 0)
                continue;

            float t = Math.Clamp(entry.Elapsed / entry.Duration, 0f, 1f);
            float alpha = Color.A * (1f - t);
            if (alpha <= 0.001f)
                continue;

            Color tint = new(Color.R, Color.G, Color.B, alpha);
            RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(this, entry.SortingLayer, entry.SortingOrder);

            for (int b = 0; b < entry.BatchCount; b++)
            {
                Mesh mesh = entry.Meshes[b];
                mesh.Upload();
                PropertyState props = entry.Props[b];
                props.Clear();
                props.SetTexture("_MainTex", entry.Textures[b] ?? Texture2D.LoadDefault(DefaultTexture.White));
                props.SetColor("_MainColor", tint);
                props.SetFloat("_TextureFade", TextureFade);

                var renderable = new MeshRenderable(
                    mesh, mat, entry.WorldMatrix, layer, props,
                    renderingLayerMask: renderMask,
                    sortKey: sortKey,
                    maskInteraction: maskInteraction);
                renderable.SetOwner(GameObject);
                renderables.Add(renderable);
            }
        }
    }

    public void ClearGhosts()
    {
        for (int i = 0; i < _pool.Count; i++)
            _pool[i].Active = false;
    }

    public override void OnDispose()
    {
        for (int i = 0; i < _pool.Count; i++)
        {
            GhostEntry entry = _pool[i];
            for (int m = 0; m < entry.Meshes.Count; m++)
                entry.Meshes[m].Dispose();
            entry.Meshes.Clear();
            entry.Props.Clear();
        }
        _pool.Clear();
    }

    private Material ResolveGhostMaterial()
    {
        if (Additive)
            return SpineShaderLibrary.ResolveAdditiveMaterial();
        return _ghostMaterial ??= SpineShaderLibrary.ResolveGhostMaterial();
    }

    private void EnsurePoolCapacity(int target)
    {
        while (_pool.Count < target)
            _pool.Add(new GhostEntry());
    }
}
