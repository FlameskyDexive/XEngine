using System;
using System.Collections.Generic;
using System.Diagnostics;
using XEngine.Collections;
using XEngine.Ecs;
using XEngine.Ecs.Graphics;
using XEngine.Ecs.Physics;
using XEngine.Jobs;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

// =============================================================================
// Dynamic World ECS Components (100% Unmanaged, Dense 16 KiB Archetype Storage)
// =============================================================================

public struct FloraPropComponent : IComponentData
{
    public Float3 BasePos;
    public float Scale;
    public float Phase;
    public byte Kind; // 0=Grass, 1=GoldFlower, 2=CrimsonFlower, 3=AzureFlower, 4=Mushroom, 5=Torch
}

public struct VoxelMobComponent : IComponentData
{
    public Float3 Velocity;
    public float Yaw;
    public float WanderTimer;
    public float WalkPhase;
    public float BodyHeightOffset;
    public float Health;
    public float AttackCooldown;
    public byte Species; // 0=Sheep, 1=Fox, 2=StoneGolem, 3=Firefly, 4=Zombie, 5=Skeleton
    public uint RngState;
}

public struct MobLimbComponent : IComponentData
{
    public Float3 RestOffset;
    public float SwingAmplitude;
    public float PhaseOffset;
    public byte IsHead;
}

public struct FallingBlockComponent : IComponentData
{
    public Float3 Velocity;
    public byte BlockId;
}

public struct DroppedItemComponent : IComponentData
{
    public Float3 BasePos;
    public float VerticalVel;
    public float Age;
    public float Phase;
    public byte BlockId;
    public byte Landed;
}

public struct DebrisBodyComponent : IComponentData
{
    public float RemainingLife;
    public float Scale;
}

// =============================================================================
// High-Density Batch Spawner (Zero Archetype Fragmentation, O(k) Column Cleanup)
// =============================================================================

public sealed unsafe class VoxelEcosystemSpawner : IDisposable
{
    private readonly VoxelWorldMap _worldMap;
    private readonly Dictionary<long, List<Entity>> _columnEntities = new(2048);
    private readonly Stack<List<Entity>> _listPool = new(512);

    // Pre-cached shared-bucketed archetypes -> ZERO sorting in EcsRenderWorld!
    private Archetype[]? _floraArchetypes;      // 6 flora kinds
    private Archetype[]? _mobBodyArchetypes;    // 6 mob species (0=Sheep, 1=Fox, 2=Golem, 3=Firefly, 4=Zombie, 5=Skeleton)
    private Archetype? _mobLimbArchetype;       // Dark hooves / legs / head children
    private Archetype? _mobWoolHeadArchetype;   // Light head for sheep
    private Archetype? _mobFoxHeadArchetype;    // Amber head for fox
    private Archetype? _mobGolemHeadArchetype;  // Stone head for golem
    private Archetype? _mobZombieHeadArchetype; // Undead night zombie head
    private Archetype? _mobSkeletonHeadArchetype; // Pale night skeleton skull
    private Archetype? _mobZombieLimbArchetype;
    private Archetype? _mobSkeletonLimbArchetype;
    private Archetype? _fallingSandArchetype;
    private Archetype? _droppedItemArchetype;
    private Archetype? _debrisArchetype;

    public int TotalFloraEntities { get; private set; }
    public int TotalMobCount { get; private set; }
    public int TotalMobPartEntities { get; private set; }
    public int ActiveFallingBlocks { get; private set; }
    public int ActiveDroppedItems { get; private set; }
    public int ActiveDebrisBodies { get; private set; }
    internal bool FloraBoundsDirty { get; set; } = true;

    /// <summary>Controls flora &amp; mob density per column across Tiers 1-3.</summary>
    public int MaxFloraPerColumn { get; set; } = 32;
    public int MaxMobsPerColumn { get; set; } = 2;

    public VoxelEcosystemSpawner(VoxelWorldMap worldMap)
    {
        _worldMap = worldMap ?? throw new ArgumentNullException(nameof(worldMap));
    }

    private void EnsureArchetypes(EntityManager em)
    {
        if (_floraArchetypes != null) return;

        Archetype baseFlora = em.CreateArchetype(
            ComponentType.ReadWrite<FloraPropComponent>(),
            ComponentType.ReadWrite<LocalTransform>(),
            ComponentType.ReadWrite<LocalToWorld>(),
            ComponentType.ReadWrite<RenderBounds>(),
            ComponentType.ReadWrite<ChunkWorldRenderBounds>());

        RenderMeshDescription[] floraDescs =
        [
            new(VoxelDynamicAssets.MeshCrossFlora, VoxelDynamicAssets.MatGrassTuft),
            new(VoxelDynamicAssets.MeshCrossFlora, VoxelDynamicAssets.MatFlowerGold),
            new(VoxelDynamicAssets.MeshCrossFlora, VoxelDynamicAssets.MatFlowerCrimson),
            new(VoxelDynamicAssets.MeshCrossFlora, VoxelDynamicAssets.MatFlowerAzure),
            new(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatMushroom),
            new(VoxelDynamicAssets.MeshTorchPrism, VoxelDynamicAssets.MatTorchGlow),
        ];

        _floraArchetypes = new Archetype[floraDescs.Length];
        for (int i = 0; i < floraDescs.Length; i++)
            _floraArchetypes[i] = GetSharedArchetype(em, baseFlora, floraDescs[i]);

        Archetype baseMobBody = em.CreateArchetype(
            ComponentType.ReadWrite<VoxelMobComponent>(),
            ComponentType.ReadWrite<LocalTransform>(),
            ComponentType.ReadWrite<PostTransformMatrix>(),
            ComponentType.ReadWrite<LocalToWorld>(),
            ComponentType.ReadWrite<RenderBounds>(),
            ComponentType.ReadWrite<ChunkWorldRenderBounds>(),
            ComponentType.ReadWrite<Child>());

        RenderMeshDescription[] mobDescs =
        [
            new(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatSheepWool),
            new(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatFoxAmber),
            new(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatGolemStone),
            new(VoxelDynamicAssets.MeshFireflyOrb, VoxelDynamicAssets.MatFireflyGlow),
            new(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatZombieBody),
            new(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatSkeletonBody),
        ];

        _mobBodyArchetypes = new Archetype[mobDescs.Length];
        for (int i = 0; i < mobDescs.Length; i++)
            _mobBodyArchetypes[i] = GetSharedArchetype(em, baseMobBody, mobDescs[i]);

        Archetype baseLimb = em.CreateArchetype(
            ComponentType.ReadWrite<MobLimbComponent>(),
            ComponentType.ReadWrite<Parent>(),
            ComponentType.ReadWrite<LocalTransform>(),
            ComponentType.ReadWrite<PostTransformMatrix>(),
            ComponentType.ReadWrite<LocalToWorld>(),
            ComponentType.ReadWrite<RenderBounds>(),
            ComponentType.ReadWrite<ChunkWorldRenderBounds>());

        _mobLimbArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatMobDark));
        _mobWoolHeadArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshMobHead, VoxelDynamicAssets.MatSheepHead));
        _mobFoxHeadArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshMobHead, VoxelDynamicAssets.MatFoxHead));
        _mobGolemHeadArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshMobHead, VoxelDynamicAssets.MatGolemHead));
        _mobZombieHeadArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshMobHead, VoxelDynamicAssets.MatZombieHead));
        _mobSkeletonHeadArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshMobHead, VoxelDynamicAssets.MatSkeletonHead));
        _mobZombieLimbArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatZombieBody));
        _mobSkeletonLimbArchetype = GetSharedArchetype(em, baseLimb, new RenderMeshDescription(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatSkeletonBody));

        Archetype baseFalling = em.CreateArchetype(
            ComponentType.ReadWrite<FallingBlockComponent>(),
            ComponentType.ReadWrite<LocalTransform>(),
            ComponentType.ReadWrite<LocalToWorld>(),
            ComponentType.ReadWrite<RenderBounds>(),
            ComponentType.ReadWrite<ChunkWorldRenderBounds>());
        _fallingSandArchetype = GetSharedArchetype(em, baseFalling, new RenderMeshDescription(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatFallingSand));

        Archetype baseDrop = em.CreateArchetype(
            ComponentType.ReadWrite<DroppedItemComponent>(),
            ComponentType.ReadWrite<LocalTransform>(),
            ComponentType.ReadWrite<LocalToWorld>(),
            ComponentType.ReadWrite<RenderBounds>(),
            ComponentType.ReadWrite<ChunkWorldRenderBounds>());
        _droppedItemArchetype = GetSharedArchetype(em, baseDrop, new RenderMeshDescription(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatDroppedGem));

        Archetype baseDebris = em.CreateArchetype(
            ComponentType.ReadWrite<DebrisBodyComponent>(),
            ComponentType.ReadWrite<PhysicsBody>(),
            ComponentType.ReadWrite<PhysicsCollider>(),
            ComponentType.ReadWrite<PhysicsMaterial>(),
            ComponentType.ReadWrite<LocalTransform>(),
            ComponentType.ReadWrite<LocalToWorld>(),
            ComponentType.ReadWrite<RenderBounds>(),
            ComponentType.ReadWrite<ChunkWorldRenderBounds>());
        _debrisArchetype = GetSharedArchetype(em, baseDebris, new RenderMeshDescription(VoxelDynamicAssets.MeshUnitCube, VoxelDynamicAssets.MatDebrisStone));
    }

    private static Archetype GetSharedArchetype(EntityManager em, Archetype baseArch, RenderMeshDescription desc)
    {
        Entity tmp = em.CreateEntity(baseArch);
        em.SetSharedComponent(tmp, desc);
        Archetype shared = em.GetArchetype(tmp);
        em.DestroyEntity(tmp);
        return shared;
    }

    /// <summary>Populates a newly generated column with biome-accurate GPU-instanced flora, torches, and hierarchical mobs.</summary>
    public void PopulateColumn(EntityManager em, int storageSlot, int seed = 133742)
    {
        EnsureArchetypes(em);
        VoxelColumnStorage* col = _worldMap.GetColumnPtr(storageSlot);
        if (col == null || col->ActiveFlag == 0 || col->FloraSpawned != 0) return;

        long key = VoxelCoords.PackColumnKey(col->ChunkX, col->ChunkZ);
        if (_columnEntities.ContainsKey(key)) return;

        List<Entity> owned = _listPool.Count > 0 ? _listPool.Pop() : new List<Entity>(64);
        owned.Clear();

        int baseX = col->ChunkX << 4;
        int baseZ = col->ChunkZ << 4;
        int floraBudget = MaxFloraPerColumn;
        int floraSpawned = 0;

        // 1. Spawn dense biome-aware grass tufts, wildflowers, mushrooms & warm surface torches.
        for (int lz = 0; lz < 16 && floraSpawned < floraBudget; lz += 2)
        {
            for (int lx = 0; lx < 16 && floraSpawned < floraBudget; lx += 2)
            {
                int idx2d = (lz << 4) | lx;
                int surfY = col->SurfaceHeights[idx2d];
                if (surfY <= VoxelCoords.SeaLevel || surfY >= VoxelCoords.WorldHeight - 3) continue;

                uint h = SimdVoxelNoise.Hash32(baseX + lx, surfY, baseZ + lz, seed + 5501);
                VoxelBiome biome = (VoxelBiome)col->BiomeMap[idx2d];
                byte topBlock = _worldMap.GetVoxel(baseX + lx, surfY, baseZ + lz);

                // Never spawn flora on leaves, water, lava, snow, ice, crystals, basalt, magma, obsidian, ash, or giant mushrooms.
                if (topBlock == (byte)VoxelId.OakLeaves || topBlock == (byte)VoxelId.BirchLeaves ||
                    topBlock == (byte)VoxelId.CherryLeaves || topBlock == (byte)VoxelId.AutumnLeavesOrange ||
                    topBlock == (byte)VoxelId.AutumnLeavesRed || topBlock == (byte)VoxelId.AutumnLeavesGold ||
                    topBlock == (byte)VoxelId.JungleLeaves || topBlock == (byte)VoxelId.WillowLeaves ||
                    topBlock == (byte)VoxelId.AcaciaLeaves || topBlock == (byte)VoxelId.PalmLeaves ||
                    topBlock == (byte)VoxelId.Water || topBlock == (byte)VoxelId.Lava ||
                    topBlock == (byte)VoxelId.Ice || topBlock == (byte)VoxelId.PackedIce || topBlock == (byte)VoxelId.BlueIce ||
                    topBlock == (byte)VoxelId.Snow || topBlock == (byte)VoxelId.Cactus ||
                    topBlock == (byte)VoxelId.SaltCrust || topBlock == (byte)VoxelId.PinkSaltBlock ||
                    topBlock == (byte)VoxelId.AmethystCrystal || topBlock == (byte)VoxelId.CyanCrystal ||
                    topBlock == (byte)VoxelId.GiantRedMushroomCap || topBlock == (byte)VoxelId.GiantBrownMushroomCap ||
                    topBlock == (byte)VoxelId.Basalt || topBlock == (byte)VoxelId.MagmaRock ||
                    topBlock == (byte)VoxelId.Obsidian || topBlock == (byte)VoxelId.VolcanicAsh)
                {
                    continue;
                }

                byte kind;
                uint roll = h & 255;
                if (roll < 3 && (biome == VoxelBiome.Plains || biome == VoxelBiome.Forest || biome == VoxelBiome.RedMesa
                    || biome == VoxelBiome.DungeonRuins || biome == VoxelBiome.AncientMossyRuins))
                {
                    kind = 5; // Glowing landmark torch!
                }
                else if (biome == VoxelBiome.Plains || biome == VoxelBiome.CherryGrove || biome == VoxelBiome.DesertOasis)
                {
                    if (roll > 170) continue;
                    kind = roll < 120 ? (byte)0 : (roll < 142 ? (byte)1 : (roll < 158 ? (byte)2 : (byte)3));
                }
                else if (biome == VoxelBiome.Forest || biome == VoxelBiome.BambooJungle || biome == VoxelBiome.SwampMarsh)
                {
                    if (roll > 155) continue;
                    kind = roll < 110 ? (byte)0 : (roll < 138 ? (byte)4 : (byte)3);
                }
                else if (biome == VoxelBiome.AutumnWoods || biome == VoxelBiome.SavannaPlateau)
                {
                    if (roll > 125) continue;
                    kind = roll < 92 ? (byte)0 : (roll < 114 ? (byte)1 : (byte)2);
                }
                else if (biome == VoxelBiome.MushroomIsland)
                {
                    if (roll > 90) continue;
                    kind = 4; // Dense mushrooms!
                }
                else if (biome == VoxelBiome.RedMesa || biome == VoxelBiome.AncientMossyRuins)
                {
                    if (roll > 48) continue;
                    kind = roll < 32 ? (byte)0 : (roll < 40 ? (byte)4 : (byte)1);
                }
                else if (biome == VoxelBiome.DungeonRuins)
                {
                    if (roll > 24) continue;
                    kind = roll < 14 ? (byte)4 : (byte)5;
                }
                else
                {
                    continue;
                }

                float ox = baseX + lx + 0.25f + ((h >> 8) & 15) * (0.5f / 15f);
                float oz = baseZ + lz + 0.25f + ((h >> 12) & 15) * (0.5f / 15f);
                float oy = surfY + 1.0f;
                float scale = kind == 4 ? 0.34f : (kind == 5 ? 1.0f : 0.72f + ((h >> 16) & 15) * 0.035f);
                float yaw = ((h >> 20) & 63) * (MathF.PI * 2f / 64f);
                Float3 pos = new(ox, kind == 4 ? oy + 0.16f : oy, oz);

                Entity e = em.CreateEntity(_floraArchetypes![kind]);
                em.SetComponent(e, new FloraPropComponent
                {
                    BasePos = pos,
                    Scale = scale,
                    Phase = yaw,
                    Kind = kind,
                });
                var xform = LocalTransform.FromPositionRotationScale(
                    pos,
                    new Float4(0f, MathF.Sin(yaw * 0.5f), 0f, MathF.Cos(yaw * 0.5f)),
                    scale);
                em.SetComponent(e, xform);
                em.SetComponent(e, new LocalToWorld { Value = xform.ToMatrix() });
                em.SetComponent(e, new RenderBounds
                {
                    Center = new Float3(pos.X, pos.Y + 0.4f * scale, pos.Z),
                    Extents = new Float3(0.45f * scale, 0.50f * scale, 0.45f * scale),
                });

                owned.Add(e);
                floraSpawned++;
                TotalFloraEntities++;
            }
        }

        // 2. Spawn hierarchical multi-part voxel mobs (Parent torso + Head + 4 animated legs!).
        for (int m = 0; m < MaxMobsPerColumn; m++)
        {
            uint mh = SimdVoxelNoise.Hash32(col->ChunkX, m * 19 + 7, col->ChunkZ, seed + 9923);
            if ((mh & 3) == 0 && m > 0) continue; // natural clustering

            int lx = 2 + (int)((mh >> 4) % 12);
            int lz = 2 + (int)((mh >> 10) % 12);
            int idx2d = (lz << 4) | lx;
            int surfY = col->SurfaceHeights[idx2d];
            if (surfY <= VoxelCoords.SeaLevel || surfY >= VoxelCoords.WorldHeight - 6) continue;

            VoxelBiome biome = (VoxelBiome)col->BiomeMap[idx2d];
            byte species = SelectMobSpecies(biome, mh);
            Float3 spawnPos = new(baseX + lx + 0.5f, surfY + 1.0f, baseZ + lz + 0.5f);
            SpawnMobHierarchy(em, spawnPos, species, mh, owned);
        }

        col->FloraSpawned = 1;
        _columnEntities[key] = owned;
        if (floraSpawned > 0) FloraBoundsDirty = true;
    }

    private static byte SelectMobSpecies(VoxelBiome biome, uint h)
    {
        uint r = (h >> 16) & 7;
        if (r == 0) return 3; // Bioluminescent Firefly wisp in any biome!
        return biome switch
        {
            VoxelBiome.Plains or VoxelBiome.CherryGrove or VoxelBiome.DesertOasis => r < 6 ? (byte)0 : (byte)1,
            VoxelBiome.Forest or VoxelBiome.AutumnWoods or VoxelBiome.BambooJungle or VoxelBiome.SavannaPlateau => r < 5 ? (byte)1 : (byte)0,
            VoxelBiome.SwampMarsh or VoxelBiome.MushroomIsland or VoxelBiome.CrystalHighlands => r < 4 ? (byte)3 : (byte)1,
            VoxelBiome.Alpine or VoxelBiome.RedMesa or VoxelBiome.IceSpikes or VoxelBiome.VolcanicCaldera or VoxelBiome.AshenWasteland => (byte)2,
            VoxelBiome.Desert or VoxelBiome.SaltFlats => r < 4 ? (byte)1 : (byte)2,
            VoxelBiome.SnowTundra => r < 5 ? (byte)1 : (byte)2,
            VoxelBiome.AncientMossyRuins or VoxelBiome.DungeonRuins => r < 5 ? (byte)2 : (byte)3,
            _ => 0,
        };
    }

    private void SpawnMobHierarchy(EntityManager em, Float3 groundPos, byte species, uint hash, List<Entity> owned, float? initialYawOverride = null)
    {
        // Body scale & leg proportions per clean-room species
        Float3 bodyScale;
        float bodyHeightOffset;
        Archetype headArch;
        Float3 headOffset;
        Float3 headScale;
        Float3 legScale;
        float legSpreadX, legSpreadZ;

        switch (species)
        {
            case 0: // Voxel Sheep
                bodyScale = new Float3(0.85f, 0.68f, 1.25f);
                bodyHeightOffset = 0.78f;
                headArch = _mobWoolHeadArchetype!;
                headOffset = new Float3(0f, 0.24f, 0.78f);
                headScale = new Float3(0.52f, 0.48f, 0.58f);
                legScale = new Float3(0.22f, 0.52f, 0.22f);
                legSpreadX = 0.26f; legSpreadZ = 0.40f;
                break;
            case 1: // Forest Fox
                bodyScale = new Float3(0.52f, 0.42f, 1.05f);
                bodyHeightOffset = 0.54f;
                headArch = _mobFoxHeadArchetype!;
                headOffset = new Float3(0f, 0.18f, 0.64f);
                headScale = new Float3(0.42f, 0.36f, 0.48f);
                legScale = new Float3(0.15f, 0.38f, 0.15f);
                legSpreadX = 0.16f; legSpreadZ = 0.34f;
                break;
            case 2: // Stone Golem
                bodyScale = new Float3(1.15f, 1.25f, 0.72f);
                bodyHeightOffset = 1.48f;
                headArch = _mobGolemHeadArchetype!;
                headOffset = new Float3(0f, 0.86f, 0.10f);
                headScale = new Float3(0.58f, 0.58f, 0.58f);
                legScale = new Float3(0.32f, 0.96f, 0.32f);
                legSpreadX = 0.36f; legSpreadZ = 0.08f;
                break;
            case 4: // Night Zombie (Hostile humanoid with outstretched arms!)
                bodyScale = new Float3(0.56f, 0.76f, 0.32f);
                bodyHeightOffset = 1.12f;
                headArch = _mobZombieHeadArchetype!;
                headOffset = new Float3(0f, 0.64f, 0.02f);
                headScale = new Float3(0.50f, 0.50f, 0.50f);
                legScale = new Float3(0.24f, 0.74f, 0.24f);
                legSpreadX = 0.16f; legSpreadZ = 0.0f;
                break;
            case 5: // Night Skeleton (Slender ivory bone humanoid!)
                bodyScale = new Float3(0.50f, 0.76f, 0.26f);
                bodyHeightOffset = 1.12f;
                headArch = _mobSkeletonHeadArchetype!;
                headOffset = new Float3(0f, 0.64f, 0.02f);
                headScale = new Float3(0.48f, 0.48f, 0.48f);
                legScale = new Float3(0.16f, 0.74f, 0.16f);
                legSpreadX = 0.16f; legSpreadZ = 0.0f;
                break;
            default: // Floating Firefly orb (single glowing entity)
                bodyScale = new Float3(1f, 1f, 1f);
                bodyHeightOffset = 2.4f + ((hash >> 20) & 7) * 0.4f;
                headArch = null!;
                headOffset = default;
                headScale = default;
                legScale = default;
                legSpreadX = 0f; legSpreadZ = 0f;
                break;
        }

        float yaw = initialYawOverride ?? (((hash >> 8) & 255) * (MathF.PI * 2f / 256f));
        Float3 rootPos = new(groundPos.X, groundPos.Y + bodyHeightOffset, groundPos.Z);
        Entity root = em.CreateEntity(_mobBodyArchetypes![species]);

        em.SetComponent(root, new VoxelMobComponent
        {
            Velocity = Float3.Zero,
            Yaw = yaw,
            WanderTimer = 1.5f + ((hash >> 12) & 31) * 0.15f,
            WalkPhase = yaw,
            BodyHeightOffset = bodyHeightOffset,
            Health = species switch { 0 => 8f, 1 => 10f, 2 => 40f, 4 => 20f, 5 => 16f, _ => 4f },
            AttackCooldown = 0f,
            Species = species,
            RngState = hash == 0 ? 0x12345678u : hash,
        });
        var rootTransform = LocalTransform.FromPositionRotation(
            rootPos,
            new Float4(0f, MathF.Sin(yaw * 0.5f), 0f, MathF.Cos(yaw * 0.5f)));
        em.SetComponent(root, rootTransform);
        em.SetComponent(root, new PostTransformMatrix { Value = Float4x4.CreateScale(bodyScale) });
        em.SetComponent(root, new LocalToWorld { Value = rootTransform.ToMatrix() * Float4x4.CreateScale(bodyScale) });
        em.SetComponent(root, new RenderBounds
        {
            Center = rootPos,
            Extents = bodyScale * 0.65f,
        });

        owned.Add(root);
        TotalMobCount++;
        TotalMobPartEntities++;

        if (species == 3) return; // Fireflies have no child limbs.

        // Create all child limb entities BEFORE acquiring root's DynamicBuffer<Child> handle (structural-change safety!).
        Entity head = SpawnMobPart(em, headArch, root, headOffset, headScale, swingAmp: 0.12f, phaseOff: 0f, isHead: 1);
        owned.Add(head);

        // 4 animated legs (or 2 legs + 2 arms for Stone Golem, Zombie, Skeleton)
        float legY = -bodyScale.Y * 0.5f - legScale.Y * 0.35f;
        bool bipedal = species == 2 || species == 4 || species == 5;
        Float3 armScale = species == 4
            ? new Float3(0.22f, 0.24f, 0.68f) // Zombie outstretched arms reaching forward!
            : (species == 5 ? new Float3(0.15f, 0.68f, 0.15f) : legScale);
        Float3[] limbOffsets = bipedal
            ? [
                new(-legSpreadX, legY, 0f),
                new( legSpreadX, legY, 0f),
                new(-bodyScale.X * 0.66f, species == 4 ? 0.22f : 0.08f, species == 4 ? 0.32f : 0f),
                new( bodyScale.X * 0.66f, species == 4 ? 0.22f : 0.08f, species == 4 ? 0.32f : 0f),
              ]
            : [
                new(-legSpreadX, legY,  legSpreadZ),
                new( legSpreadX, legY,  legSpreadZ),
                new(-legSpreadX, legY, -legSpreadZ),
                new( legSpreadX, legY, -legSpreadZ),
              ];

        Archetype limbArch = species == 4 ? _mobZombieLimbArchetype! : (species == 5 ? _mobSkeletonLimbArchetype! : _mobLimbArchetype!);
        float[] phases = [0f, MathF.PI, MathF.PI, 0f];
        Entity l0 = SpawnMobPart(em, limbArch, root, limbOffsets[0], legScale, swingAmp: 0.45f, phaseOff: phases[0], isHead: 0);
        Entity l1 = SpawnMobPart(em, limbArch, root, limbOffsets[1], legScale, swingAmp: 0.45f, phaseOff: phases[1], isHead: 0);
        Entity l2 = SpawnMobPart(em, limbArch, root, limbOffsets[2], armScale, swingAmp: species == 4 ? 0.14f : 0.45f, phaseOff: phases[2], isHead: 0);
        Entity l3 = SpawnMobPart(em, limbArch, root, limbOffsets[3], armScale, swingAmp: species == 4 ? 0.14f : 0.45f, phaseOff: phases[3], isHead: 0);
        owned.Add(l0);
        owned.Add(l1);
        owned.Add(l2);
        owned.Add(l3);

        DynamicBuffer<Child> children = em.GetBuffer<Child>(root);
        children.Add(new Child { Value = head });
        children.Add(new Child { Value = l0 });
        children.Add(new Child { Value = l1 });
        children.Add(new Child { Value = l2 });
        children.Add(new Child { Value = l3 });
    }

    private Entity SpawnMobPart(
        EntityManager em,
        Archetype arch,
        Entity parent,
        Float3 restOffset,
        Float3 scale,
        float swingAmp,
        float phaseOff,
        byte isHead)
    {
        Entity part = em.CreateEntity(arch);
        em.SetComponent(part, new MobLimbComponent
        {
            RestOffset = restOffset,
            SwingAmplitude = swingAmp,
            PhaseOffset = phaseOff,
            IsHead = isHead,
        });
        em.SetComponent(part, new Parent { Value = parent });
        var local = LocalTransform.FromPosition(restOffset);
        em.SetComponent(part, local);
        em.SetComponent(part, new PostTransformMatrix { Value = Float4x4.CreateScale(scale) });
        em.SetComponent(part, new LocalToWorld { Value = local.ToMatrix() * Float4x4.CreateScale(scale) });
        em.SetComponent(part, new RenderBounds { Center = Float3.Zero, Extents = scale * 0.7f });
        TotalMobPartEntities++;
        return part;
    }

    /// <summary>Destroys all flora &amp; mob entities owned by an unloaded column in O(k).</summary>
    public void DespawnColumn(EntityManager em, int cx, int cz)
    {
        long key = VoxelCoords.PackColumnKey(cx, cz);
        if (!_columnEntities.Remove(key, out List<Entity>? owned))
            return;

        for (int i = 0; i < owned.Count; i++)
        {
            Entity e = owned[i];
            if (!em.Exists(e)) continue;
            if (em.HasComponent<FloraPropComponent>(e)) TotalFloraEntities = Math.Max(0, TotalFloraEntities - 1);
            else if (em.HasComponent<VoxelMobComponent>(e))
            {
                TotalMobCount = Math.Max(0, TotalMobCount - 1);
                TotalMobPartEntities = Math.Max(0, TotalMobPartEntities - 1);
            }
            else if (em.HasComponent<MobLimbComponent>(e))
            {
                TotalMobPartEntities = Math.Max(0, TotalMobPartEntities - 1);
            }
            em.DestroyEntity(e);
        }

        owned.Clear();
        _listPool.Push(owned);
        FloraBoundsDirty = true;
    }

    public void SpawnShowcaseMob(EntityManager em, Float3 groundPos, byte species, uint seed, float? initialYawOverride = null)
    {
        EnsureArchetypes(em);
        int cx = VoxelCoords.FloorDiv16((int)MathF.Floor(groundPos.X));
        int cz = VoxelCoords.FloorDiv16((int)MathF.Floor(groundPos.Z));
        long key = VoxelCoords.PackColumnKey(cx, cz);
        if (!_columnEntities.TryGetValue(key, out List<Entity>? owned))
        {
            owned = _listPool.Count > 0 ? _listPool.Pop() : new List<Entity>(16);
            owned.Clear();
            _columnEntities[key] = owned;
        }
        SpawnMobHierarchy(em, groundPos, species, seed, owned, initialYawOverride);
    }

    public Entity SpawnFallingBlock(EntityManager em, Float3 position, VoxelId block)
    {
        EnsureArchetypes(em);
        Entity e = em.CreateEntity(_fallingSandArchetype!);
        em.SetComponent(e, new FallingBlockComponent { Velocity = Float3.Zero, BlockId = (byte)block });
        var xf = LocalTransform.FromPosition(position);
        em.SetComponent(e, xf);
        em.SetComponent(e, new LocalToWorld { Value = xf.ToMatrix() });
        em.SetComponent(e, new RenderBounds { Center = position, Extents = new Float3(0.5f, 0.5f, 0.5f) });
        ActiveFallingBlocks++;
        return e;
    }

    public Entity SpawnDroppedItem(EntityManager em, Float3 position, VoxelId block)
    {
        EnsureArchetypes(em);
        Entity e = em.CreateEntity(_droppedItemArchetype!);
        em.SetComponent(e, new DroppedItemComponent
        {
            BasePos = position,
            VerticalVel = 3.2f,
            Age = 0f,
            Phase = (position.X + position.Z) * 0.7f,
            BlockId = (byte)block,
            Landed = 0,
        });
        var xf = LocalTransform.FromPositionRotationScale(position, new Float4(0, 0, 0, 1), 0.34f);
        em.SetComponent(e, xf);
        em.SetComponent(e, new LocalToWorld { Value = xf.ToMatrix() });
        em.SetComponent(e, new RenderBounds { Center = position, Extents = new Float3(0.28f, 0.28f, 0.28f) });
        ActiveDroppedItems++;
        return e;
    }

    public void SpawnJitterDebrisBurst(EntityManager em, Float3 origin, int count, int seed)
    {
        EnsureArchetypes(em);
        for (int i = 0; i < count; i++)
        {
            uint h = SimdVoxelNoise.Hash32(i, seed, count, 6199);
            float angle = ((h & 1023) / 1024f) * MathF.PI * 2f;
            float speed = 4.5f + (((h >> 10) & 255) / 255f) * 9.5f;
            float upVel = 5.5f + (((h >> 18) & 255) / 255f) * 8.0f;
            float scale = 0.24f + (((h >> 26) & 31) / 31f) * 0.22f;

            Float3 pos = origin + new Float3(MathF.Cos(angle) * 0.6f, 0.4f + (i % 4) * 0.25f, MathF.Sin(angle) * 0.6f);
            Float3 vel = new(MathF.Cos(angle) * speed, upVel, MathF.Sin(angle) * speed);

            Entity e = em.CreateEntity(_debrisArchetype!);
            em.SetComponent(e, new DebrisBodyComponent { RemainingLife = 6.0f, Scale = scale });
            em.SetComponent(e, new PhysicsBody
            {
                Position = pos,
                LinearVelocity = vel,
                Rotation = new Float4(0f, 0f, 0f, 1f),
                AngularVelocity = new Float3(vel.Z * 0.6f, vel.X * 0.4f, -vel.Y * 0.5f),
                Mass = 1.0f,
                IsStatic = false,
            });
            em.SetComponent(e, new PhysicsCollider
            {
                Shape = PhysicsShapeType.Box,
                Size = new Float3(scale, scale, scale),
            });
            em.SetComponent(e, new PhysicsMaterial { Friction = 0.6f, Restitution = 0.35f });
            var xf = LocalTransform.FromPositionRotationScale(pos, new Float4(0, 0, 0, 1), scale);
            em.SetComponent(e, xf);
            em.SetComponent(e, new LocalToWorld { Value = xf.ToMatrix() });
            em.SetComponent(e, new RenderBounds { Center = pos, Extents = new Float3(scale, scale, scale) });
            ActiveDebrisBodies++;
        }
    }

    internal void DecrementFalling() => ActiveFallingBlocks = Math.Max(0, ActiveFallingBlocks - 1);
    internal void DecrementDropped() => ActiveDroppedItems = Math.Max(0, ActiveDroppedItems - 1);
    internal void DecrementDebris() => ActiveDebrisBodies = Math.Max(0, ActiveDebrisBodies - 1);
    internal void DecrementMob(int partsRemoved)
    {
        TotalMobCount = Math.Max(0, TotalMobCount - 1);
        TotalMobPartEntities = Math.Max(0, TotalMobPartEntities - partsRemoved);
    }

    public void Dispose()
    {
        _columnEntities.Clear();
        _listPool.Clear();
    }
}

// =============================================================================
// Parallel IJobChunk Simulation Kernels (0 B/frame steady-state allocation!)
// =============================================================================

public struct MobAiChunkJob : IJobChunk
{
    public ComponentTypeHandle<VoxelMobComponent> MobHandle;
    public ComponentTypeHandle<LocalTransform> TransformHandle;
    public ComponentTypeHandle<RenderBounds> BoundsHandle;
    public VoxelWorldMapReader WorldMap;
    public Float3 PlayerPos;
    public float DayFactor;
    public byte PursuePlayer;
    public float DeltaTime;
    public float SimTime;

    public void Execute(Chunk chunk)
    {
        Span<VoxelMobComponent> mobs = chunk.GetComponentData(ref MobHandle);
        Span<LocalTransform> xforms = chunk.GetComponentData(ref TransformHandle);
        Span<RenderBounds> bounds = chunk.GetComponentData(ref BoundsHandle);
        float dt = DeltaTime;
        float t = SimTime;

        for (int i = 0; i < mobs.Length; i++)
        {
            ref VoxelMobComponent m = ref mobs[i];
            Float3 pos = xforms[i].Position;
            if (m.AttackCooldown > 0f) m.AttackCooldown = MathF.Max(0f, m.AttackCooldown - dt);

            bool isHostile = m.Species == 4 || m.Species == 5;
            if (isHostile && DayFactor > 0.58f)
                m.Health -= dt * 3.5f; // Classic MC undead burn in morning sunlight!

            bool chasing = false;
            if (isHostile && PursuePlayer != 0)
            {
                float dx = PlayerPos.X - pos.X;
                float dz = PlayerPos.Z - pos.Z;
                float d2 = dx * dx + dz * dz;
                if (d2 > 1.2f && d2 < 24f * 24f)
                {
                    m.Yaw = MathF.Atan2(dx, dz);
                    chasing = true;
                }
            }

            if (!chasing)
            {
                m.WanderTimer -= dt;
                if (m.WanderTimer <= 0f)
                {
                    m.RngState = m.RngState * 1664525u + 1013904223u;
                    m.Yaw += (((m.RngState >> 16) & 255) / 255f - 0.5f) * 2.4f;
                    m.WanderTimer = 1.6f + ((m.RngState >> 8) & 255) / 255f * 3.2f;
                }
            }

            float speed = m.Species switch
            {
                0 => 1.65f, // Sheep
                1 => 3.25f, // Fox
                2 => 1.20f, // Stone Golem
                4 => chasing ? 3.10f : 1.55f, // Zombie
                5 => chasing ? 2.75f : 1.65f, // Skeleton
                _ => 2.10f, // Firefly
            };

            float dirX = MathF.Sin(m.Yaw);
            float dirZ = MathF.Cos(m.Yaw);
            float nx = pos.X + dirX * speed * dt;
            float nz = pos.Z + dirZ * speed * dt;

            if (m.Species == 3)
            {
                // Firefly hovers gently above terrain surface!
                int surfY = WorldMap.GetSurfaceHeight((int)MathF.Floor(nx), (int)MathF.Floor(nz));
                float targetY = MathF.Max(surfY + m.BodyHeightOffset, VoxelCoords.SeaLevel + 2f) + MathF.Sin(t * 3.2f + m.WalkPhase) * 0.65f;
                pos = new Float3(nx, pos.Y + (targetY - pos.Y) * MathF.Min(1f, dt * 3.5f), nz);
                m.WalkPhase += dt * 4f;
            }
            else
            {
                int wx = (int)MathF.Floor(nx);
                int wz = (int)MathF.Floor(nz);
                int nextSurf = WorldMap.GetSurfaceHeight(wx, wz);
                float curFootY = pos.Y - m.BodyHeightOffset;

                // Turn away from deep water or steep cliffs (> 1.5 blocks).
                if (nextSurf <= VoxelCoords.SeaLevel || MathF.Abs((nextSurf + 1f) - curFootY) > 1.6f)
                {
                    m.Yaw += 1.9f;
                    m.WanderTimer = 0.8f;
                }
                else
                {
                    float targetY = nextSurf + 1f + m.BodyHeightOffset;
                    pos = new Float3(nx, pos.Y + (targetY - pos.Y) * MathF.Min(1f, dt * 10f), nz);
                    m.WalkPhase += dt * speed * 3.6f;
                }
            }

            float halfYaw = m.Yaw * 0.5f;
            xforms[i] = new LocalTransform
            {
                Position = pos,
                Scale = xforms[i].Scale,
                Rotation = new Float4(0f, MathF.Sin(halfYaw), 0f, MathF.Cos(halfYaw)),
            };
            bounds[i].Center = pos;
        }
    }
}

public struct MobLimbAnimChunkJob : IJobChunk
{
    public ComponentTypeHandle<MobLimbComponent> LimbHandle;
    public ComponentTypeHandle<Parent> ParentHandle;
    public ComponentTypeHandle<LocalTransform> TransformHandle;
    public ComponentLookup<VoxelMobComponent> MobLookup;

    public void Execute(Chunk chunk)
    {
        Span<MobLimbComponent> limbs = chunk.GetComponentData(ref LimbHandle);
        Span<Parent> parents = chunk.GetComponentData(ref ParentHandle);
        Span<LocalTransform> xforms = chunk.GetComponentData(ref TransformHandle);

        for (int i = 0; i < limbs.Length; i++)
        {
            Entity p = parents[i].Value;
            if (!MobLookup.HasComponent(p)) continue;

            VoxelMobComponent mob = MobLookup[p];
            ref readonly MobLimbComponent limb = ref limbs[i];
            float angle = MathF.Sin(mob.WalkPhase + limb.PhaseOffset) * limb.SwingAmplitude;
            float half = angle * 0.5f;
            Float4 rot = limb.IsHead != 0
                ? new Float4(0f, MathF.Sin(half * 0.6f), 0f, MathF.Cos(half * 0.6f))
                : new Float4(MathF.Sin(half), 0f, 0f, MathF.Cos(half));

            xforms[i] = new LocalTransform
            {
                Position = limb.RestOffset,
                Scale = 1f,
                Rotation = rot,
            };
        }
    }
}

public struct DroppedItemChunkJob : IJobChunk
{
    public ComponentTypeHandle<DroppedItemComponent> ItemHandle;
    public ComponentTypeHandle<LocalTransform> TransformHandle;
    public ComponentTypeHandle<RenderBounds> BoundsHandle;
    public VoxelWorldMapReader WorldMap;
    public float DeltaTime;

    public void Execute(Chunk chunk)
    {
        Span<DroppedItemComponent> items = chunk.GetComponentData(ref ItemHandle);
        Span<LocalTransform> xforms = chunk.GetComponentData(ref TransformHandle);
        Span<RenderBounds> bounds = chunk.GetComponentData(ref BoundsHandle);
        float dt = DeltaTime;

        for (int i = 0; i < items.Length; i++)
        {
            ref DroppedItemComponent item = ref items[i];
            item.Age += dt;

            if (item.Landed == 0)
            {
                item.VerticalVel -= 18f * dt;
                float ny = item.BasePos.Y + item.VerticalVel * dt;
                int wx = (int)MathF.Floor(item.BasePos.X);
                int wy = (int)MathF.Floor(ny - 0.2f);
                int wz = (int)MathF.Floor(item.BasePos.Z);
                if (WorldMap.IsSolid(wx, wy, wz))
                {
                    item.BasePos.Y = wy + 1.28f;
                    item.VerticalVel = 0f;
                    item.Landed = 1;
                }
                else
                {
                    item.BasePos.Y = ny;
                }
            }

            float bob = MathF.Sin(item.Age * 3.6f + item.Phase) * 0.14f;
            float spin = (item.Age * 2.2f + item.Phase) * 0.5f;
            Float3 pos = new(item.BasePos.X, item.BasePos.Y + bob, item.BasePos.Z);

            xforms[i] = new LocalTransform
            {
                Position = pos,
                Scale = 0.34f,
                Rotation = new Float4(0f, MathF.Sin(spin), 0f, MathF.Cos(spin)),
            };
            bounds[i].Center = pos;
        }
    }
}

public struct SyncDebrisFromPhysicsJob : IJobChunk
{
    public ComponentTypeHandle<DebrisBodyComponent> DebrisHandle;
    public ComponentTypeHandle<PhysicsBody> BodyHandle;
    public ComponentTypeHandle<LocalTransform> TransformHandle;
    public ComponentTypeHandle<RenderBounds> BoundsHandle;
    public float DeltaTime;

    public void Execute(Chunk chunk)
    {
        Span<DebrisBodyComponent> debris = chunk.GetComponentData(ref DebrisHandle);
        Span<PhysicsBody> bodies = chunk.GetComponentData(ref BodyHandle);
        Span<LocalTransform> xforms = chunk.GetComponentData(ref TransformHandle);
        Span<RenderBounds> bounds = chunk.GetComponentData(ref BoundsHandle);
        float dt = DeltaTime;

        for (int i = 0; i < debris.Length; i++)
        {
            debris[i].RemainingLife -= dt;
            ref readonly PhysicsBody body = ref bodies[i];
            xforms[i] = new LocalTransform
            {
                Position = body.Position,
                Rotation = body.Rotation,
                Scale = debris[i].Scale,
            };
            bounds[i].Center = body.Position;
        }
    }
}

public struct UpdateChildWorldBoundsJob : IJobChunk
{
    public ComponentTypeHandle<LocalToWorld> LtwHandle;
    public ComponentTypeHandle<RenderBounds> BoundsHandle;

    public void Execute(Chunk chunk)
    {
        Span<LocalToWorld> ltws = chunk.GetComponentData(ref LtwHandle);
        Span<RenderBounds> bounds = chunk.GetComponentData(ref BoundsHandle);
        for (int i = 0; i < ltws.Length; i++)
        {
            Float4 c3 = ltws[i].Value.c3;
            bounds[i].Center = new Float3(c3.X, c3.Y, c3.Z);
        }
    }
}

public struct UpdateDynamicChunkBoundsJob : IJobChunk
{
    public ComponentTypeHandle<RenderBounds> BoundsHandle;
    public uint SystemVersion;

    public void Execute(Chunk chunk)
    {
        if (!chunk.Has<ChunkWorldRenderBounds>()) return;
        Span<RenderBounds> cols = chunk.GetComponentData(ref BoundsHandle);
        chunk.SetChunkComponentData(new ChunkWorldRenderBounds
        {
            Value = RenderCulling.ComputeMergedBounds(cols),
            IsValid = 1,
        }, SystemVersion);
    }
}

/// <summary>
/// Orchestrates all dynamic DOTS world simulation jobs (mobs, hierarchical limbs, dropped items,
/// falling sand/gravel solidifying into terrain, Jitter2 blast debris sync, and chunk render bounds)
/// with 0 B/frame steady-state allocation.
/// </summary>
public sealed class VoxelEcosystemSimulator : IDisposable
{
    private readonly VoxelWorldMap _worldMap;
    private readonly VoxelEcosystemSpawner _spawner;
    private readonly LocalToWorldSystem _ltwSystem;

    private EntityQuery? _mobQuery;
    private EntityQuery? _limbQuery;
    private EntityQuery? _itemQuery;
    private EntityQuery? _fallingQuery;
    private EntityQuery? _debrisQuery;
    private EntityQuery? _floraQuery;

    private NativeList<Entity> _destroyScratch;
    private NativeList<Int3> _placePosScratch;
    private NativeList<byte> _placeBlockScratch;

    private float _simTime;
    private bool _disposed;

    public double LastMobSimMs { get; private set; }
    public double LastLtwMs { get; private set; }
    public double LastBoundsMs { get; private set; }

    public VoxelEcosystemSimulator(
        VoxelWorldMap worldMap,
        VoxelEcosystemSpawner spawner,
        LocalToWorldSystem ltwSystem)
    {
        _worldMap = worldMap ?? throw new ArgumentNullException(nameof(worldMap));
        _spawner = spawner ?? throw new ArgumentNullException(nameof(spawner));
        _ltwSystem = ltwSystem ?? throw new ArgumentNullException(nameof(ltwSystem));
        _destroyScratch = new NativeList<Entity>(64, Allocator.Persistent);
        _placePosScratch = new NativeList<Int3>(64, Allocator.Persistent);
        _placeBlockScratch = new NativeList<byte>(64, Allocator.Persistent);
    }

    private void EnsureQueries(EntityManager em)
    {
        if (_mobQuery != null) return;
        _mobQuery = em.Query(new EntityQueryBuilder().WithAll<VoxelMobComponent>().WithAll<LocalTransform>().WithAll<RenderBounds>().Build()).Inner;
        _limbQuery = em.Query(new EntityQueryBuilder().WithAll<MobLimbComponent>().WithAll<Parent>().WithAll<LocalTransform>().WithAll<LocalToWorld>().WithAll<RenderBounds>().Build()).Inner;
        _itemQuery = em.Query(new EntityQueryBuilder().WithAll<DroppedItemComponent>().WithAll<LocalTransform>().WithAll<RenderBounds>().Build()).Inner;
        _fallingQuery = em.Query(new EntityQueryBuilder().WithAll<FallingBlockComponent>().WithAll<LocalTransform>().WithAll<RenderBounds>().Build()).Inner;
        _debrisQuery = em.Query(new EntityQueryBuilder().WithAll<DebrisBodyComponent>().WithAll<PhysicsBody>().WithAll<LocalTransform>().WithAll<RenderBounds>().Build()).Inner;
        _floraQuery = em.Query(new EntityQueryBuilder().WithAll<FloraPropComponent>().WithAll<RenderBounds>().WithAll<ChunkWorldRenderBounds>().Build()).Inner;
    }

    public void Step(World world, PhysicsWorldBridge? physicsBridge, float dt, Float3 playerPos = default, float dayFactor = 1.0f, bool pursuePlayer = false)
    {
        EntityManager em = world.EntityManager;
        EnsureQueries(em);
        _simTime += dt;
        VoxelWorldMapReader mapReader = _worldMap.AsReader();

        long t0 = Stopwatch.GetTimestamp();

        // 1. Parallel Mob AI over 1,000 - 4,000 passive & hostile night mobs!
        int mobChunks = _mobQuery!.CalculateChunkCount();
        if (mobChunks > 0)
        {
            var mobJob = new MobAiChunkJob
            {
                MobHandle = em.GetComponentTypeHandle<VoxelMobComponent>(isReadOnly: false),
                TransformHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: false),
                BoundsHandle = em.GetComponentTypeHandle<RenderBounds>(isReadOnly: false),
                WorldMap = mapReader,
                PlayerPos = playerPos,
                DayFactor = dayFactor,
                PursuePlayer = pursuePlayer ? (byte)1 : (byte)0,
                DeltaTime = dt,
                SimTime = _simTime,
            };
            using NativeArray<Chunk> chunks = _mobQuery.ToArchetypeChunkArray(Allocator.TempJob);
            ChunkJobScheduler.ScheduleParallel(ref mobJob, chunks, chunksPerBatch: Math.Max(1, chunks.Length / Math.Max(1, JobScheduler.WorkerCount))).Complete();
        }

        // 2. Parallel Hierarchical Mob Limb Animation (Parent -> Child)!
        int limbChunks = _limbQuery!.CalculateChunkCount();
        if (limbChunks > 0)
        {
            var limbJob = new MobLimbAnimChunkJob
            {
                LimbHandle = em.GetComponentTypeHandle<MobLimbComponent>(isReadOnly: true),
                ParentHandle = em.GetComponentTypeHandle<Parent>(isReadOnly: true),
                TransformHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: false),
                MobLookup = em.GetComponentLookup<VoxelMobComponent>(isReadOnly: true),
            };
            using NativeArray<Chunk> chunks = _limbQuery.ToArchetypeChunkArray(Allocator.TempJob);
            ChunkJobScheduler.ScheduleParallel(ref limbJob, chunks, chunksPerBatch: Math.Max(1, chunks.Length / Math.Max(1, JobScheduler.WorkerCount))).Complete();
        }

        // 3. Dropped pickup items bounce & spin
        int itemChunks = _itemQuery!.CalculateChunkCount();
        if (itemChunks > 0)
        {
            var itemJob = new DroppedItemChunkJob
            {
                ItemHandle = em.GetComponentTypeHandle<DroppedItemComponent>(isReadOnly: false),
                TransformHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: false),
                BoundsHandle = em.GetComponentTypeHandle<RenderBounds>(isReadOnly: false),
                WorldMap = mapReader,
                DeltaTime = dt,
            };
            using NativeArray<Chunk> chunks = _itemQuery.ToArchetypeChunkArray(Allocator.TempJob);
            ChunkJobScheduler.ScheduleParallel(ref itemJob, chunks, chunksPerBatch: 1).Complete();
        }

        // 4. Falling Sand/Gravel gravity + solidification into VoxelWorldMap
        StepFallingBlocks(em, dt);

        // 5. Optional Jitter2 Blast Debris step & pose sync
        int debrisChunks = _debrisQuery!.CalculateChunkCount();
        if (debrisChunks > 0 && physicsBridge != null)
        {
            physicsBridge.Step(MathF.Min(dt, 1f / 30f));
            var syncJob = new SyncDebrisFromPhysicsJob
            {
                DebrisHandle = em.GetComponentTypeHandle<DebrisBodyComponent>(isReadOnly: false),
                BodyHandle = em.GetComponentTypeHandle<PhysicsBody>(isReadOnly: true),
                TransformHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: false),
                BoundsHandle = em.GetComponentTypeHandle<RenderBounds>(isReadOnly: false),
                DeltaTime = dt,
            };
            using NativeArray<Chunk> chunks = _debrisQuery.ToArchetypeChunkArray(Allocator.TempJob);
            ChunkJobScheduler.ScheduleParallel(ref syncJob, chunks, chunksPerBatch: 1).Complete();
            ExpireOldDebris(em);
        }

        LastMobSimMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;

        // 6. LocalToWorldSystem propagates root + Parent->Child limb transforms!
        long t1 = Stopwatch.GetTimestamp();
        var sysState = new SystemState(world);
        _ltwSystem.OnUpdate(ref sysState);
        LastLtwMs = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;

        // 7. Sync child limb RenderBounds to world space & refresh 2-level ChunkWorldRenderBounds!
        long t2 = Stopwatch.GetTimestamp();
        if (limbChunks > 0)
        {
            var childBoundsJob = new UpdateChildWorldBoundsJob
            {
                LtwHandle = em.GetComponentTypeHandle<LocalToWorld>(isReadOnly: true),
                BoundsHandle = em.GetComponentTypeHandle<RenderBounds>(isReadOnly: false),
            };
            using NativeArray<Chunk> chunks = _limbQuery.ToArchetypeChunkArray(Allocator.TempJob);
            ChunkJobScheduler.ScheduleParallel(ref childBoundsJob, chunks, chunksPerBatch: Math.Max(1, chunks.Length / Math.Max(1, JobScheduler.WorkerCount))).Complete();
        }

        // Refresh 2-level ChunkWorldRenderBounds ONLY for moving dynamic queries + static flora when topology changed!
        RefreshQueryChunkBounds(em, _mobQuery!);
        RefreshQueryChunkBounds(em, _limbQuery!);
        if (itemChunks > 0) RefreshQueryChunkBounds(em, _itemQuery!);
        if (_fallingQuery!.CalculateChunkCount() > 0) RefreshQueryChunkBounds(em, _fallingQuery!);
        if (debrisChunks > 0) RefreshQueryChunkBounds(em, _debrisQuery!);
        if (_spawner.FloraBoundsDirty)
        {
            _spawner.FloraBoundsDirty = false;
            RefreshQueryChunkBounds(em, _floraQuery!);
        }
        LastBoundsMs = (Stopwatch.GetTimestamp() - t2) * 1000.0 / Stopwatch.Frequency;
    }

    private static void RefreshQueryChunkBounds(EntityManager em, EntityQuery query)
    {
        int chunkCount = query.CalculateChunkCount();
        if (chunkCount == 0) return;
        var boundsJob = new UpdateDynamicChunkBoundsJob
        {
            BoundsHandle = em.GetComponentTypeHandle<RenderBounds>(isReadOnly: true),
            SystemVersion = em.GlobalSystemVersion,
        };
        using NativeArray<Chunk> chunks = query.ToArchetypeChunkArray(Allocator.TempJob);
        ChunkJobScheduler.ScheduleParallel(ref boundsJob, chunks, chunksPerBatch: Math.Max(1, chunks.Length / Math.Max(1, JobScheduler.WorkerCount))).Complete();
    }

    private void StepFallingBlocks(EntityManager em, float dt)
    {
        if (_fallingQuery!.CalculateChunkCount() == 0) return;

        _destroyScratch.Clear();
        _placePosScratch.Clear();
        _placeBlockScratch.Clear();

        var fallHandle = em.GetComponentTypeHandle<FallingBlockComponent>(isReadOnly: false);
        var xformHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: false);
        var boundsHandle = em.GetComponentTypeHandle<RenderBounds>(isReadOnly: false);

        foreach (Chunk chunk in _fallingQuery.Chunks)
        {
            ReadOnlySpan<Entity> ents = chunk.Entities;
            Span<FallingBlockComponent> falls = chunk.GetComponentData(ref fallHandle);
            Span<LocalTransform> xforms = chunk.GetComponentData(ref xformHandle);
            Span<RenderBounds> bounds = chunk.GetComponentData(ref boundsHandle);

            for (int i = 0; i < falls.Length; i++)
            {
                falls[i].Velocity.Y = MathF.Max(-28f, falls[i].Velocity.Y - 22f * dt);
                Float3 pos = xforms[i].Position;
                float nextY = pos.Y + falls[i].Velocity.Y * dt;
                int wx = (int)MathF.Floor(pos.X);
                int wyBelow = (int)MathF.Floor(nextY - 0.5f);
                int wz = (int)MathF.Floor(pos.Z);

                if (wyBelow <= 0 || _worldMap.IsSolid(wx, wyBelow, wz))
                {
                    _destroyScratch.Add(ents[i]);
                    _placePosScratch.Add(new Int3(wx, wyBelow + 1, wz));
                    _placeBlockScratch.Add(falls[i].BlockId);
                }
                else
                {
                    pos.Y = nextY;
                    xforms[i].Position = pos;
                    bounds[i].Center = pos;
                }
            }
        }

        for (int i = 0; i < _destroyScratch.Length; i++)
        {
            Int3 cell = _placePosScratch[i];
            if ((uint)cell.Y < VoxelCoords.WorldHeight)
                _worldMap.TrySetVoxel(cell.X, cell.Y, cell.Z, (VoxelId)_placeBlockScratch[i]);
            em.DestroyEntity(_destroyScratch[i]);
            _spawner.DecrementFalling();
        }
    }

    private void ExpireOldDebris(EntityManager em)
    {
        _destroyScratch.Clear();
        var debrisHandle = em.GetComponentTypeHandle<DebrisBodyComponent>(isReadOnly: true);
        foreach (Chunk chunk in _debrisQuery!.Chunks)
        {
            ReadOnlySpan<Entity> ents = chunk.Entities;
            Span<DebrisBodyComponent> deb = chunk.GetComponentData(ref debrisHandle);
            for (int i = 0; i < deb.Length; i++)
            {
                if (deb[i].RemainingLife <= 0f)
                    _destroyScratch.Add(ents[i]);
            }
        }

        for (int i = 0; i < _destroyScratch.Length; i++)
        {
            em.DestroyEntity(_destroyScratch[i]);
            _spawner.DecrementDebris();
        }
    }

    /// <summary>
    /// Melee ray-cone attack against nearby ECS mobs: applies damage, knockback, loot drop &amp; despawn on kill.
    /// </summary>
    public bool TryMeleeAttackMob(
        EntityManager em,
        Float3 eyePos,
        Float3 forward,
        float reach,
        int damage,
        out Float3 hitPos,
        out bool killed,
        out byte hitSpecies)
    {
        EnsureQueries(em);
        hitPos = default;
        killed = false;
        hitSpecies = 0;

        float bestDist = reach;
        Entity bestEntity = default;
        Float3 bestPos = default;
        byte bestSpecies = 0;

        var mobHandle = em.GetComponentTypeHandle<VoxelMobComponent>(isReadOnly: true);
        var xformHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: true);

        foreach (Chunk chunk in _mobQuery!.Chunks)
        {
            ReadOnlySpan<Entity> ents = chunk.Entities;
            ReadOnlySpan<VoxelMobComponent> mobs = chunk.GetComponentData(ref mobHandle);
            ReadOnlySpan<LocalTransform> xfs = chunk.GetComponentData(ref xformHandle);
            for (int i = 0; i < ents.Length; i++)
            {
                if (mobs[i].Species == 3) continue; // don't melee tiny ambient fireflies
                Float3 toMob = xfs[i].Position - eyePos;
                float dist = Float3.Length(toMob);
                if (dist > bestDist || dist < 0.25f) continue;
                float align = Float3.Dot(toMob / dist, forward);
                if (align < 0.78f) continue;
                bestDist = dist;
                bestEntity = ents[i];
                bestPos = xfs[i].Position;
                bestSpecies = mobs[i].Species;
            }
        }

        if (!em.Exists(bestEntity)) return false;

        VoxelMobComponent mob = em.GetComponent<VoxelMobComponent>(bestEntity);
        LocalTransform xf = em.GetComponent<LocalTransform>(bestEntity);
        mob.Health -= Math.Max(1, damage);
        Float3 knock = Float3.Normalize(new Float3(forward.X, 0f, forward.Z));
        xf.Position += knock * 1.15f + new Float3(0f, 0.35f, 0f);
        em.SetComponent(bestEntity, mob);
        em.SetComponent(bestEntity, xf);

        hitPos = bestPos;
        hitSpecies = bestSpecies;

        if (mob.Health <= 0f)
        {
            killed = true;
            DestroyMobWithChildren(em, bestEntity);
            VoxelId dropBlock = bestSpecies switch
            {
                0 => VoxelId.CoalOre, // mapped to food/loot by caller
                4 => VoxelId.IronOre,
                5 => VoxelId.CoalOre,
                _ => VoxelId.GoldOre,
            };
            _spawner.SpawnDroppedItem(em, bestPos, dropBlock);
        }
        return true;
    }

    /// <summary>
    /// Pulls nearby <see cref="DroppedItemComponent"/> pickups magnetically into <paramref name="inventory"/>,
    /// applies hostile mob contact damage in survival mode, and cleans up sun-burned undead mobs.
    /// </summary>
    public void StepSurvivalInteractions(
        EntityManager em,
        Float3 playerFootPos,
        VoxelInventory inventory,
        bool survivalMode,
        float dt,
        out int itemsPickedUp,
        out float hostileDamage)
    {
        EnsureQueries(em);
        itemsPickedUp = 0;
        hostileDamage = 0f;

        // 1. Magnetic Dropped-Item Pickup (0 B steady-state when empty)
        if (_itemQuery!.CalculateChunkCount() > 0)
        {
            _destroyScratch.Clear();
            var itemHandle = em.GetComponentTypeHandle<DroppedItemComponent>(isReadOnly: false);
            var xfHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: false);
            Float3 magnetTarget = playerFootPos + new Float3(0f, 0.9f, 0f);

            foreach (Chunk chunk in _itemQuery.Chunks)
            {
                ReadOnlySpan<Entity> ents = chunk.Entities;
                Span<DroppedItemComponent> items = chunk.GetComponentData(ref itemHandle);
                Span<LocalTransform> xfs = chunk.GetComponentData(ref xfHandle);
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i].Age < 0.25f) continue;
                    Float3 delta = magnetTarget - items[i].BasePos;
                    float distSq = delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z;
                    if (distSq < 1.15f * 1.15f)
                    {
                        VoxelItemId id = VoxelItemCatalog.FromDroppedBlockByte(items[i].BlockId);
                        if (id != VoxelItemId.None && inventory.AddItem(id, 1) > 0)
                        {
                            itemsPickedUp++;
                            _destroyScratch.Add(ents[i]);
                        }
                    }
                    else if (distSq < 3.4f * 3.4f)
                    {
                        float d = MathF.Sqrt(distSq);
                        items[i].BasePos += (delta / d) * (9.5f * dt);
                        xfs[i].Position = items[i].BasePos;
                    }
                }
            }

            for (int i = 0; i < _destroyScratch.Length; i++)
            {
                if (em.Exists(_destroyScratch[i]))
                {
                    em.DestroyEntity(_destroyScratch[i]);
                    _spawner.DecrementDropped();
                }
            }
        }

        // 2. Hostile Mob Melee Contact + Daylight Burn Despawn
        if (_mobQuery!.CalculateChunkCount() > 0)
        {
            _destroyScratch.Clear();
            var mobHandle = em.GetComponentTypeHandle<VoxelMobComponent>(isReadOnly: false);
            var xfHandle = em.GetComponentTypeHandle<LocalTransform>(isReadOnly: true);

            foreach (Chunk chunk in _mobQuery.Chunks)
            {
                ReadOnlySpan<Entity> ents = chunk.Entities;
                Span<VoxelMobComponent> mobs = chunk.GetComponentData(ref mobHandle);
                ReadOnlySpan<LocalTransform> xfs = chunk.GetComponentData(ref xfHandle);
                for (int i = 0; i < mobs.Length; i++)
                {
                    if (mobs[i].Health <= 0f)
                    {
                        _destroyScratch.Add(ents[i]);
                        continue;
                    }
                    if (!survivalMode || (mobs[i].Species != 4 && mobs[i].Species != 5)) continue;
                    Float3 d = xfs[i].Position - playerFootPos;
                    float distSq = d.X * d.X + d.Y * d.Y + d.Z * d.Z;
                    if (distSq < 1.85f * 1.85f && mobs[i].AttackCooldown <= 0f)
                    {
                        mobs[i].AttackCooldown = 1.15f;
                        hostileDamage += mobs[i].Species == 4 ? 3.0f : 2.5f;
                    }
                }
            }

            for (int i = 0; i < _destroyScratch.Length; i++)
                DestroyMobWithChildren(em, _destroyScratch[i]);
        }
    }

    private void DestroyMobWithChildren(EntityManager em, Entity root)
    {
        if (!em.Exists(root)) return;
        int removed = 1;
        if (em.HasBuffer<Child>(root))
        {
            DynamicBuffer<Child> children = em.GetBuffer<Child>(root);
            // Copy child handles before destroying to keep structural changes safe
            Span<Entity> kids = stackalloc Entity[Math.Min(children.Length, 16)];
            for (int k = 0; k < kids.Length; k++) kids[k] = children[k].Value;
            for (int k = 0; k < kids.Length; k++)
            {
                if (em.Exists(kids[k])) { em.DestroyEntity(kids[k]); removed++; }
            }
        }
        em.DestroyEntity(root);
        _spawner.DecrementMob(removed);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_destroyScratch.IsCreated) _destroyScratch.Dispose();
        if (_placePosScratch.IsCreated) _placePosScratch.Dispose();
        if (_placeBlockScratch.IsCreated) _placeBlockScratch.Dispose();
    }
}
