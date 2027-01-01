using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Zero-GameObject, 0 B/frame steady-state GPU-instanced 3D voxel particle renderer:
/// - Biome ambient weather motes (Sakura petals, Autumn leaves, Snowflakes, Volcanic ash &amp; embers, Crystal spores, Night fireflies)
/// - Campfire wood-smoke &amp; rising HDR-blooming fire sparks near the camera
/// - Gravity-driven block-break debris bursts on digging / TNT blasts
/// Uses 1 static unit cube mesh + 12 pre-allocated <see cref="InstanceData"/> buckets (0 VBO re-uploads, 0 B/frame GC!).
/// </summary>
public sealed class VoxelParticleRenderer : IDisposable
{
    private const int PalCount = 14;
    private const int BucketCapacity = 160;
    private const int MaxParticles = 512;

    private struct Particle
    {
        public Float3 Pos;
        public Float3 Vel;
        public float Size;
        public float Age;
        public float MaxLife;
        public float Gravity;
        public float FlutterPhase;
        public byte PalIdx;
        public byte Active;
    }

    private readonly Particle[] _particles = new Particle[MaxParticles];
    private readonly InstanceData[][] _bucketInstances = new InstanceData[PalCount][];
    private readonly int[] _bucketCounts = new int[PalCount];
    private readonly Float3[] _bucketMin = new Float3[PalCount];
    private readonly Float3[] _bucketMax = new Float3[PalCount];
    private readonly Material[] _materials = new Material[PalCount];
    private readonly ParticleBucketRenderable[] _renderables = new ParticleBucketRenderable[PalCount];

    private Mesh? _cubeMesh;
    private Texture2D? _whiteTex;
    private int _cursor;
    private uint _rng = 0x51A7F9B3u;
    private float _ambientAccum;
    private float _hearthAccum;
    private bool _initialized;
    private bool _attached;
    private bool _disposed;

    public bool Enabled { get; set; } = true;
    public int ActiveCount { get; private set; }

    public void InitializeGpuResources()
    {
        if (_initialized || _disposed) return;
        _initialized = true;

        _cubeMesh = Mesh.CreateCube(Float3.One);
        _cubeMesh.Name = "DotsVoxelParticleCube";
        _whiteTex = new Texture2D(1, 1, false, TextureImageFormat.Color4b) { Name = "DotsVoxelParticleWhite" };
        _whiteTex.SetData<byte>(new byte[] { 255, 255, 255, 255 }.AsMemory());

        Shader std = Shader.LoadDefault(DefaultShader.Standard);

        // 12 biome & hearth HDR-calibrated PBR materials (emissive ones softly bloom in HDR!)
        (Color albedo, Color emit, float emitInt)[] defs =
        [
            (new Color(0.96f, 0.68f, 0.81f, 1f), new Color(0.35f, 0.18f, 0.26f, 1f), 0.35f), // 0 sakura petal
            (new Color(0.93f, 0.72f, 0.22f, 1f), new Color(0.30f, 0.20f, 0.04f, 1f), 0.25f), // 1 autumn gold leaf
            (new Color(0.80f, 0.24f, 0.18f, 1f), new Color(0.26f, 0.06f, 0.04f, 1f), 0.20f), // 2 autumn crimson leaf
            (new Color(0.96f, 0.98f, 1.00f, 1f), new Color(0.36f, 0.42f, 0.50f, 1f), 0.40f), // 3 snowflake
            (new Color(0.76f, 0.78f, 0.82f, 1f), new Color(0.18f, 0.18f, 0.20f, 1f), 0.20f), // 4 campfire smoke
            (new Color(1.00f, 0.52f, 0.12f, 1f), new Color(1.00f, 0.46f, 0.08f, 1f), 3.60f), // 5 fiery ember (HDR bloom!)
            (new Color(1.00f, 0.92f, 0.46f, 1f), new Color(1.00f, 0.84f, 0.28f, 1f), 4.20f), // 6 bright spark (HDR bloom!)
            (new Color(0.83f, 0.48f, 1.00f, 1f), new Color(0.78f, 0.36f, 1.00f, 1f), 3.00f), // 7 amethyst spore
            (new Color(0.34f, 0.94f, 0.99f, 1f), new Color(0.22f, 0.90f, 0.98f, 1f), 3.20f), // 8 cyan spore
            (new Color(0.86f, 1.00f, 0.42f, 1f), new Color(0.82f, 1.00f, 0.30f, 1f), 4.40f), // 9 night firefly (HDR bloom!)
            (new Color(0.58f, 0.44f, 0.30f, 1f), Color.Black, 0.0f),                         // 10 dirt/wood chip
            (new Color(0.54f, 0.55f, 0.58f, 1f), Color.Black, 0.0f),                         // 11 stone chip
            (new Color(0.76f, 0.88f, 1.00f, 1f), new Color(0.45f, 0.64f, 0.88f, 1f), 0.72f), // 12 rain streak
            (new Color(0.94f, 0.97f, 1.00f, 1f), new Color(0.45f, 0.52f, 0.62f, 1f), 0.45f), // 13 storm snow flurry
        ];

        for (int b = 0; b < PalCount; b++)
        {
            var m = new Material(std) { Name = $"DotsVoxelParticleMat_{b}" };
            m.SetTexture("_MainTex", _whiteTex);
            m.SetColor("_MainColor", defs[b].albedo);
            m.SetFloat("_Metallic", 0.0f);
            m.SetFloat("_Roughness", 0.72f);
            if (defs[b].emitInt > 0f)
            {
                m.SetColor("_EmissionColor", defs[b].emit);
                m.SetFloat("_EmissionIntensity", defs[b].emitInt);
            }
            _materials[b] = m;
            _bucketInstances[b] = new InstanceData[BucketCapacity];
            _renderables[b] = new ParticleBucketRenderable(_cubeMesh, m, _bucketInstances[b]);
        }
    }

    public void AttachToRenderPipeline()
    {
        if (_attached || _disposed) return;
        RenderPipeline.OnCollectAdditionalRenderables += CollectIntoPipeline;
        _attached = true;
    }

    public void DetachFromRenderPipeline()
    {
        if (!_attached) return;
        RenderPipeline.OnCollectAdditionalRenderables -= CollectIntoPipeline;
        _attached = false;
    }

    /// <summary>Spawns a burst of gravity-falling voxel debris chips when a block is broken or blasted.</summary>
    public void EmitBlockBreakBurst(Float3 center, VoxelId block, int count = 16)
    {
        byte pal = block switch
        {
            VoxelId.CherryLeaves or VoxelId.CherryPetalGrass => 0,
            VoxelId.AutumnLeavesGold => 1,
            VoxelId.AutumnLeavesRed or VoxelId.Brick or VoxelId.Poppy => 2,
            VoxelId.Snow or VoxelId.SaltCrust => 3,
            VoxelId.Lava or VoxelId.Campfire or VoxelId.MagmaRock => 5,
            VoxelId.Torch or VoxelId.Lantern or VoxelId.Glowstone => 6,
            VoxelId.AmethystBlock or VoxelId.AmethystCrystal => 7,
            VoxelId.CyanCrystal or VoxelId.Ice or VoxelId.PackedIce or VoxelId.BlueIce => 8,
            VoxelId.Dirt or VoxelId.OakLog or VoxelId.OakPlanks or VoxelId.Grass => 10,
            _ => 11,
        };
        for (int i = 0; i < count; i++)
        {
            Float3 off = new((NextFloat() - 0.5f) * 0.7f, (NextFloat() - 0.5f) * 0.7f, (NextFloat() - 0.5f) * 0.7f);
            Float3 vel = new((NextFloat() - 0.5f) * 4.5f, 2.2f + NextFloat() * 3.2f, (NextFloat() - 0.5f) * 4.5f);
            Spawn(center + off, vel, 0.11f + NextFloat() * 0.08f, 0.50f + NextFloat() * 0.45f, gravity: 14.5f, pal);
        }
    }

    /// <summary>Spawns rising campfire wood-smoke &amp; embers from a world cell.</summary>
    public void EmitCampfirePlume(Float3 cellCenter)
    {
        Spawn(
            cellCenter + new Float3((NextFloat() - 0.5f) * 0.35f, 0.55f, (NextFloat() - 0.5f) * 0.35f),
            new Float3((NextFloat() - 0.5f) * 0.38f, 1.45f + NextFloat() * 0.65f, (NextFloat() - 0.5f) * 0.38f),
            size: 0.22f + NextFloat() * 0.12f,
            life: 2.4f + NextFloat() * 1.4f,
            gravity: -0.25f,
            palIdx: 4);

        if ((NextUInt() & 2) == 0)
        {
            Spawn(
                cellCenter + new Float3((NextFloat() - 0.5f) * 0.25f, 0.45f, (NextFloat() - 0.5f) * 0.25f),
                new Float3((NextFloat() - 0.5f) * 0.9f, 2.3f + NextFloat() * 1.1f, (NextFloat() - 0.5f) * 0.9f),
                size: 0.09f,
                life: 1.2f + NextFloat() * 0.7f,
                gravity: -0.4f,
                palIdx: (byte)((NextUInt() & 1) == 0 ? 5 : 6));
        }
    }

    /// <summary>Steps all active particles (including biome weather rain/snow streaks) with 0 B/frame allocation.</summary>
    public void Update(VoxelWorldMap map, Float3 focusPos, VoxelBiome biome, float dayFactor, float dt, float rainStrength = 0f)
    {
        if (_disposed || !_initialized) return;
        if (!Enabled)
        {
            for (int b = 0; b < PalCount; b++) _renderables[b].Enabled = false;
            ActiveCount = 0;
            return;
        }

        // 1. Spawn biome-tailored ambient atmosphere particles around camera/glider
        _ambientAccum += dt * 36f;
        int toSpawn = (int)_ambientAccum;
        _ambientAccum -= toSpawn;
        bool isNight = dayFactor < 0.48f;

        for (int s = 0; s < toSpawn && s < 4; s++)
            SpawnBiomeAmbientMote(focusPos, biome, isNight);

        // 1b. Dynamic Rainstorm Streaks / Snow Flurries when raining (0 B/frame!)
        if (rainStrength > 0.05f && !VoxelWeatherSystem.IsDryBiome(biome))
        {
            bool snowy = VoxelWeatherSystem.IsSnowBiome(biome);
            int precipCount = (int)MathF.Ceiling(rainStrength * (snowy ? 12f : 28f));
            for (int k = 0; k < precipCount; k++)
            {
                Float3 pPos = focusPos + new Float3((NextFloat() - 0.5f) * 24f, -1f + NextFloat() * 14f, (NextFloat() - 0.35f) * 24f);
                if (snowy)
                    Spawn(pPos, new Float3(1.5f + NextFloat(), -3.6f - NextFloat() * 1.4f, 0.8f), 0.16f, 2.8f, 0f, 13);
                else
                    Spawn(pPos, new Float3(-1.4f, -20.0f - NextFloat() * 6.0f, -0.4f), 0.055f, 0.72f, 0f, 12);
            }
        }

        // 2. Sample a few nearby surface cells for Campfire / Torch plumes (0 alloc)
        _hearthAccum += dt;
        if (_hearthAccum >= 0.08f)
        {
            _hearthAccum = 0f;
            int fx = (int)MathF.Floor(focusPos.X);
            int fy = (int)MathF.Floor(focusPos.Y);
            int fz = (int)MathF.Floor(focusPos.Z);
            for (int k = 0; k < 12; k++)
            {
                int wx = fx + (int)(NextUInt() % 33) - 16;
                int wz = fz + (int)(NextUInt() % 33) - 16;
                int wy = fy + (int)(NextUInt() % 17) - 10;
                if ((uint)wy >= VoxelCoords.WorldHeight) continue;
                byte b = map.GetVoxel(wx, wy, wz);
                if (b == (byte)VoxelId.Campfire)
                    EmitCampfirePlume(new Float3(wx + 0.5f, wy, wz + 0.5f));
                else if (VoxelCatalog.IsTorch(b) || b == (byte)VoxelId.Lantern)
                    Spawn(new Float3(wx + 0.5f, wy + 0.78f, wz + 0.5f), new Float3((NextFloat() - 0.5f) * 0.25f, 0.85f, (NextFloat() - 0.5f) * 0.25f), 0.07f, 0.9f, -0.15f, 6);
            }
        }

        // 3. Reset bucket counters & bounds (0 alloc)
        for (int b = 0; b < PalCount; b++)
        {
            _bucketCounts[b] = 0;
            _bucketMin[b] = new Float3(float.MaxValue);
            _bucketMax[b] = new Float3(float.MinValue);
        }

        int alive = 0;
        for (int i = 0; i < MaxParticles; i++)
        {
            ref Particle p = ref _particles[i];
            if (p.Active == 0) continue;

            p.Age += dt;
            if (p.Age >= p.MaxLife)
            {
                p.Active = 0;
                continue;
            }

            p.Vel.Y -= p.Gravity * dt;
            float sway = MathF.Sin(p.Age * 3.4f + p.FlutterPhase) * 0.45f;
            p.Pos += new Float3((p.Vel.X + sway * (p.Gravity < 1f ? 1f : 0f)) * dt, p.Vel.Y * dt, p.Vel.Z * dt);

            int b = p.PalIdx;
            if ((uint)b >= PalCount) continue;
            int idx = _bucketCounts[b];
            if (idx >= BucketCapacity) continue;

            float life01 = p.Age / p.MaxLife;
            float fadeScale = life01 > 0.75f ? (1f - (life01 - 0.75f) / 0.25f) : (life01 < 0.1f ? life01 / 0.1f : 1f);
            float sc = MathF.Max(0.02f, p.Size * fadeScale);

            float sx = b == 12 ? sc * 0.85f : sc;
            float sy = b == 12 ? sc * 21.0f : sc; // Crisp visible pouring raindrop streaks!
            float sz = b == 12 ? sc * 0.85f : sc;
            _bucketInstances[b][idx] = new InstanceData(new Float4x4(
                new Float4(sx, 0f, 0f, 0f),
                new Float4(0f, sy, 0f, 0f),
                new Float4(0f, 0f, sz, 0f),
                new Float4(p.Pos, 1f)));
            _bucketCounts[b] = idx + 1;
            _bucketMin[b] = new Float3(
                MathF.Min(_bucketMin[b].X, p.Pos.X - sc),
                MathF.Min(_bucketMin[b].Y, p.Pos.Y - sc),
                MathF.Min(_bucketMin[b].Z, p.Pos.Z - sc));
            _bucketMax[b] = new Float3(
                MathF.Max(_bucketMax[b].X, p.Pos.X + sc),
                MathF.Max(_bucketMax[b].Y, p.Pos.Y + sc),
                MathF.Max(_bucketMax[b].Z, p.Pos.Z + sc));
            alive++;
        }

        ActiveCount = alive;

        // 4. Submit exact active instance count via IRenderable.GetInstanceCount() (0 zero-fill, 0 wasted GPU vertices!)
        for (int b = 0; b < PalCount; b++)
        {
            int count = _bucketCounts[b];
            if (count == 0)
            {
                _renderables[b].Enabled = false;
                _renderables[b].ActiveInstanceCount = 0;
                continue;
            }

            _renderables[b].Enabled = true;
            _renderables[b].ActiveInstanceCount = count;
            _renderables[b].SetBounds(focusPos, new AABB(_bucketMin[b] - Float3.One, _bucketMax[b] + Float3.One));
        }
    }

    private void SpawnBiomeAmbientMote(Float3 focusPos, VoxelBiome biome, bool isNight)
    {
        Float3 spread = new((NextFloat() - 0.5f) * 44f, (NextFloat() - 0.35f) * 20f, (NextFloat() - 0.25f) * 44f);
        Float3 pos = focusPos + spread;

        switch (biome)
        {
            case VoxelBiome.CherryGrove:
                Spawn(pos + new Float3(0, 8f, 0), new Float3(1.4f, -1.6f - NextFloat(), 0.7f), 0.16f, 3.8f, 0f, 0);
                break;
            case VoxelBiome.AutumnWoods:
                Spawn(pos + new Float3(0, 8f, 0), new Float3(1.6f, -1.9f - NextFloat(), 0.8f), 0.17f, 3.6f, 0f, (byte)((NextUInt() & 1) == 0 ? 1 : 2));
                break;
            case VoxelBiome.SnowTundra:
            case VoxelBiome.IceSpikes:
            case VoxelBiome.Alpine:
                Spawn(pos + new Float3(0, 10f, 0), new Float3(1.2f, -2.8f - NextFloat() * 1.4f, 0.5f), 0.14f, 3.4f, 0f, 3);
                break;
            case VoxelBiome.VolcanicCaldera:
            case VoxelBiome.AshenWasteland:
            case VoxelBiome.DungeonRuins:
                bool ember = (NextUInt() & 2) == 0;
                Spawn(pos - new Float3(0, 6f, 0), new Float3((NextFloat() - 0.5f) * 1.4f, ember ? 2.8f + NextFloat() * 2.0f : 1.1f, (NextFloat() - 0.5f) * 1.4f),
                    ember ? 0.15f : 0.14f, 3.0f, 0f, ember ? (byte)((NextUInt() & 1) == 0 ? 5 : 6) : (byte)4);
                break;
            case VoxelBiome.CrystalHighlands:
            case VoxelBiome.MushroomIsland:
                Spawn(pos, new Float3((NextFloat() - 0.5f) * 0.8f, 0.65f + NextFloat() * 0.8f, (NextFloat() - 0.5f) * 0.8f),
                    0.14f, 3.5f, 0f, (byte)((NextUInt() & 1) == 0 ? 7 : 8));
                break;
            default:
                if (isNight)
                    Spawn(pos, new Float3((NextFloat() - 0.5f) * 1.2f, (NextFloat() - 0.5f) * 0.6f, (NextFloat() - 0.5f) * 1.2f), 0.14f, 3.8f, 0f, 9);
                break;
        }
    }

    private void Spawn(Float3 pos, Float3 vel, float size, float life, float gravity, byte palIdx)
    {
        int idx = _cursor;
        _cursor = (_cursor + 1) % MaxParticles;
        _particles[idx] = new Particle
        {
            Pos = pos,
            Vel = vel,
            Size = size,
            Age = 0f,
            MaxLife = life,
            Gravity = gravity,
            FlutterPhase = NextFloat() * MathF.PI * 2f,
            PalIdx = palIdx,
            Active = 1,
        };
    }

    private uint NextUInt()
    {
        uint x = _rng;
        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
        return _rng = x;
    }

    private float NextFloat() => (NextUInt() & 0xFFFF) * (1f / 65535f);

    private void CollectIntoPipeline(Scene scene, Camera camera, List<IRenderable> destination)
    {
        if (!_initialized) return;
        for (int b = 0; b < PalCount; b++)
        {
            if (_renderables[b] is { Enabled: true })
                destination.Add(_renderables[b]);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachFromRenderPipeline();
        bool alive = Graphics.BackendDevice != null && Graphics.BackendDevice.IsInitialized;
        if (_initialized)
        {
            for (int b = 0; b < PalCount; b++)
            {
                if (_materials[b] is null) continue;
                if (alive) _materials[b].Dispose();
                else GC.SuppressFinalize(_materials[b]);
            }
        }
        if (alive) { _cubeMesh?.Dispose(); _whiteTex?.Dispose(); }
        else
        {
            if (_cubeMesh is not null) GC.SuppressFinalize(_cubeMesh);
            if (_whiteTex is not null) GC.SuppressFinalize(_whiteTex);
        }
    }

    private sealed class ParticleBucketRenderable : IRenderable
    {
        private readonly PropertyState _props = new();
        private readonly Mesh _mesh;
        private readonly Material _mat;
        private readonly InstanceData[] _instances;
        private Float3 _pos;
        private AABB _bounds;
        public bool Enabled;
        public int ActiveInstanceCount;

        public ParticleBucketRenderable(Mesh mesh, Material mat, InstanceData[] instances)
        {
            _mesh = mesh;
            _mat = mat;
            _instances = instances;
        }

        public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
        public bool ReceiveShadows => false;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;
        public int GetInstanceCount() => ActiveInstanceCount;
        public Float4x4 GetWorldToObjectMatrix(in Float4x4 model) => Float4x4.Identity;

        public void SetBounds(Float3 pos, AABB bounds) { _pos = pos; _bounds = bounds; }
        public Material GetMaterial() => _mat;
        public int GetLayer() => 0;
        public Float3 GetPosition() => _pos;
        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = _props;
            mesh = _mesh;
            model = Float4x4.Identity;
            instanceData = _instances;
        }
        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = Enabled;
            bounds = _bounds;
        }
    }
}
