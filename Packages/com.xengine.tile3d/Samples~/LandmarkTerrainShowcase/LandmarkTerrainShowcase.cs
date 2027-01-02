// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tile3D.Samples;

/// <summary>
/// Builds a stylized coastal island diorama using layered <see cref="TileLayerPipeline"/> masks,
/// seamless albedo terrain textures, separated top/cliff meshes, original procedural 3D landmarks
/// (watchtower lighthouse, ruin arch, crystal obelisk), and deterministically scattered trees and boulders.
/// </summary>
public sealed class LandmarkTerrainShowcase : MonoBehaviour
{
    public int Width { get; set; } = 56;
    public int Height { get; set; } = 56;
    public int Seed { get; set; } = 2027;
    public float CellSize { get; set; } = 1f;
    public string TextureDirectory { get; set; } = string.Empty;

    public int TreeCount { get; private set; }
    public int BoulderCount { get; private set; }
    public int LandmarkCount { get; private set; }
    public TileGrid2D? LandGrid { get; private set; }
    public TileGrid2D? BeachGrid { get; private set; }
    public TileGrid2D? TerraceGrid { get; private set; }

    private readonly List<Texture2D> _ownedTextures = new();
    private readonly List<Material> _ownedMaterials = new();
    private readonly List<Mesh> _ownedMeshes = new();
    private readonly List<GameObject> _ownedChildren = new();

    public override void Start() => BuildShowcase();

    public override void OnRemovedFromScene() => Clear();

    public void Clear()
    {
        for (int i = 0; i < _ownedChildren.Count; i++)
        {
            GameObject go = _ownedChildren[i];
            if (go.IsDisposed) continue;
            GameObject?.Scene?.Remove(go);
            go.Dispose();
        }
        _ownedChildren.Clear();

        for (int i = 0; i < _ownedMeshes.Count; i++)
            if (!_ownedMeshes[i].IsDisposed) _ownedMeshes[i].Dispose();
        _ownedMeshes.Clear();

        for (int i = 0; i < _ownedMaterials.Count; i++)
            if (!_ownedMaterials[i].IsDisposed) _ownedMaterials[i].Dispose();
        _ownedMaterials.Clear();

        for (int i = 0; i < _ownedTextures.Count; i++)
            if (!_ownedTextures[i].IsDisposed) _ownedTextures[i].Dispose();
        _ownedTextures.Clear();

        TreeCount = 0;
        BoulderCount = 0;
        LandmarkCount = 0;
    }

    public void BuildShowcase()
    {
        if (GameObject is null) return;
        Clear();

        Material waterMat = CreateTexturedMaterial("water_caustics.png", new Color(0.88f, 0.94f, 0.98f, 1f));
        Material sandMat = CreateTexturedMaterial("sand_shore.png", new Color(0.95f, 0.91f, 0.84f, 1f));
        Material grassMat = CreateTexturedMaterial("grass_meadow.png", new Color(0.92f, 0.98f, 0.90f, 1f));
        Material cliffMat = CreateTexturedMaterial("cliff_rock.png", new Color(0.92f, 0.88f, 0.84f, 1f));
        Material cobbleMat = CreateTexturedMaterial("stone_cobble.png", new Color(0.94f, 0.90f, 0.86f, 1f));
        Material ruinMat = CreateTexturedMaterial("ruin_masonry.png", new Color(0.96f, 0.94f, 0.90f, 1f));

        Texture2D whiteTex = Texture2D.FromRgbaPixels(new byte[] { 255, 255, 255, 255 }, 1, 1, generateMipmaps: false, srgbSampling: true);
        _ownedTextures.Add(whiteTex);

        Material roofMat = CreateColoredMaterial(new Color(0.14f, 0.34f, 0.46f, 1f), whiteTex);
        Material beaconMat = CreateColoredMaterial(new Color(1.0f, 0.80f, 0.24f, 1f), whiteTex);
        Material crystalMat = CreateColoredMaterial(new Color(0.14f, 0.72f, 0.92f, 1f), whiteTex);
        Material trunkMat = CreateColoredMaterial(new Color(0.28f, 0.18f, 0.10f, 1f), whiteTex);
        Material leafDarkMat = CreateColoredMaterial(new Color(0.10f, 0.30f, 0.14f, 1f), whiteTex);
        Material leafMidMat = CreateColoredMaterial(new Color(0.14f, 0.38f, 0.18f, 1f), whiteTex);
        Material leafTipMat = CreateColoredMaterial(new Color(0.20f, 0.48f, 0.22f, 1f), whiteTex);

        // 1. Evaluate multi-tier occupancy masks using TileLayerPipeline.
        TileLayerPipeline pipeline = new();

        TileLayerSpec landSpec = new()
        {
            Name = "Land",
            Generator = new FbmHeightMaskGenerator
            {
                Frequency = 0.068f,
                Octaves = 4,
                Threshold = 0.27f,
                RadialIslandFalloff = true,
                FalloffStrength = 0.42f,
            },
        };
        landSpec.Modifiers.Add(new SmoothModifier { Iterations = 2, FillThreshold = 5, ClearThreshold = 3 });
        landSpec.Modifiers.Add(new IslandFilterModifier { KeepLargestOnly = true });
        landSpec.Modifiers.Add(new BorderFrameModifier { Thickness = 6, Solid = false });
        pipeline.Layers.Add(landSpec);

        TileLayerSpec beachSpec = new()
        {
            Name = "Beach",
            Generator = new ShapeStampGenerator { RadiusX = 0f, RadiusY = 0f },
        };
        beachSpec.Modifiers.Add(new CombineLayerModifier { SourceLayerName = "Land", Mode = GridMergeMode.Union });
        beachSpec.Modifiers.Add(new MorphologyModifier { Operation = MorphologyOperation.Dilate, Radius = 2 });
        beachSpec.Modifiers.Add(new BorderFrameModifier { Thickness = 2, Solid = false });
        pipeline.Layers.Add(beachSpec);

        TileLayerSpec terraceSpec = new()
        {
            Name = "Terrace",
            Generator = new ShapeStampGenerator
            {
                Shape = StampShape.Ellipse,
                CenterX = 0.5f,
                CenterY = 0.54f,
                RadiusX = 0.11f,
                RadiusY = 0.10f,
            },
        };
        terraceSpec.Modifiers.Add(new CombineLayerModifier { SourceLayerName = "Land", Mode = GridMergeMode.Intersect });
        pipeline.Layers.Add(terraceSpec);

        pipeline.Evaluate(Width, Height, Seed);
        TileGrid2D land = pipeline.GetLayer("Land")!;
        TileGrid2D beach = pipeline.GetLayer("Beach")!;
        TileGrid2D terrace = pipeline.GetLayer("Terrace")!;

        // Guarantee a crisp southern promenade path stopping cleanly at the southern shore of the island.
        int cx = Width / 2;
        int cy = Height / 2;
        int roadStartY = cy - 11;
        for (int y = cy; y >= 5; y--)
        {
            if (land.Get(cx, y)) roadStartY = y;
            else break;
        }
        TileGrid2D road = new(Width, Height);
        for (int y = roadStartY; y <= cy; y++)
        {
            for (int x = cx - 1; x <= cx + 1; x++)
            {
                if (!land.Get(x, y)) continue;
                road.Set(x, y, true);
            }
        }
        // Guarantee central terrace dais cells are occupied so the crystal obelisk sits cleanly.
        for (int y = cy - 2; y <= cy + 2; y++)
        {
            for (int x = cx - 2; x <= cx + 2; x++)
            {
                land.Set(x, y, true);
                beach.Set(x, y, true);
                terrace.Set(x, y, true);
            }
        }

        LandGrid = land;
        BeachGrid = beach;
        TerraceGrid = terrace;

        // 2. Build Wide Ocean Plane (no visible horizon corner cutting the frame).
        Mesh oceanMesh = CreatePlaneMesh("Ocean", 360f, 360f, uvScale: 0.12f);
        CreateChildMesh("Ocean", oceanMesh, waterMat, new Float3(Width * CellSize * 0.5f, 0f, Height * CellSize * 0.5f));

        // 3. Build Layered Terrain Meshes (beach, grass top, cliff walls, terrace, cobblestone road).
        TileMeshBuildOptions beachOpts = new()
        {
            CellSize = CellSize,
            BaseY = -0.1f,
            WallHeight = 0.58f,
            UvScale = 0.25f,
            GenerateWalls = true,
            MergeCoplanarRuns = true,
        };
        AddChunkedLayer("BeachTier", beach, beachOpts, sandMat);

        TileMeshBuildOptions grassTopOpts = new()
        {
            CellSize = CellSize,
            BaseY = 0.45f,
            WallHeight = 1.15f,
            UvScale = 0.22f,
            GenerateWalls = false,
            MergeCoplanarRuns = true,
        };
        AddChunkedLayer("GrassTop", land, grassTopOpts, grassMat);

        TileMeshBuildOptions grassWallOpts = new()
        {
            CellSize = CellSize,
            BaseY = 0.45f,
            WallHeight = 1.15f,
            UvScale = 0.35f,
            GenerateWalls = true,
            SkipTopCap = true,
            MergeCoplanarRuns = true,
        };
        AddChunkedLayer("GrassCliffs", land, grassWallOpts, cliffMat);

        TileMeshBuildOptions terraceTopOpts = new()
        {
            CellSize = CellSize,
            BaseY = 1.55f,
            WallHeight = 0.90f,
            UvScale = 0.30f,
            GenerateWalls = false,
            MergeCoplanarRuns = true,
        };
        AddChunkedLayer("TerraceTop", terrace, terraceTopOpts, cobbleMat);

        TileMeshBuildOptions terraceWallOpts = new()
        {
            CellSize = CellSize,
            BaseY = 1.55f,
            WallHeight = 0.90f,
            UvScale = 0.38f,
            GenerateWalls = true,
            SkipTopCap = true,
            MergeCoplanarRuns = true,
        };
        AddChunkedLayer("TerraceCliffs", terrace, terraceWallOpts, cliffMat);

        TileMeshBuildOptions roadOpts = new()
        {
            CellSize = CellSize,
            BaseY = 1.56f,
            WallHeight = 0.12f,
            UvScale = 0.42f,
            GenerateWalls = true,
            MergeCoplanarRuns = true,
        };
        AddChunkedLayer("CobbleRoad", road, roadOpts, cobbleMat);

        // 4. Build 3 Iconic Procedural 3D Landmarks.
        Float3 obeliskPos = new((cx + 0.5f) * CellSize, 2.45f, (cy + 0.5f) * CellSize);
        BuildCrystalObelisk(obeliskPos, ruinMat, crystalMat);
        LandmarkCount++;

        int archGy = Math.Min(cy - 6, roadStartY + 3);
        Float3 archPos = new((cx + 0.5f) * CellSize, 1.68f, (archGy + 0.5f) * CellSize);
        BuildRuinArch(archPos, ruinMat);
        LandmarkCount++;

        (int towerGx, int towerGy) = FindWatchtowerCell(land, terrace, cx - 10, cy + 5);
        Float3 towerPos = new((towerGx + 0.5f) * CellSize, 1.60f, (towerGy + 0.5f) * CellSize);
        BuildWatchtower(towerPos, ruinMat, roofMat, beaconMat);
        LandmarkCount++;

        // 5. Scatter Stylized Pine Trees & Coastal Boulders deterministically.
        TileScatterOptions treeOpts = new()
        {
            Filter = ScatterCellFilter.InteriorOnly,
            Density = 0.42f,
            CellSize = CellSize,
            SurfaceY = 1.60f,
            PositionJitter = 0.25f,
            MinScale = 0.90f,
            MaxScale = 1.45f,
            VariantCount = 3,
            MinSpacingCells = 2,
        };
        List<TilePlacementEntry> trees = Tile3DScatterer.Generate(land, Seed + 101, in treeOpts);
        Mesh trunkMesh = CreateCylinderMesh("PineTrunk", 0.18f, 0.26f, 1.35f, 7);
        Mesh cone1 = CreateCylinderMesh("PineTier1", 0.04f, 1.15f, 1.55f, 8);
        Mesh cone2 = CreateCylinderMesh("PineTier2", 0.03f, 0.92f, 1.35f, 8);
        Mesh cone3 = CreateCylinderMesh("PineTier3", 0.02f, 0.68f, 1.10f, 8);

        for (int i = 0; i < trees.Count; i++)
        {
            TilePlacementEntry t = trees[i];
            if (terrace.Get(t.GridX, t.GridY) || road.Get(t.GridX, t.GridY)) continue;
            if (DistSq(t.GridX, t.GridY, towerGx, towerGy) <= 12f) continue;
            if (DistSq(t.GridX, t.GridY, cx, archGy) <= 20f) continue;
            if (Math.Abs(t.GridX - cx) <= 3 && t.GridY < cy) continue;

            BuildPineTree(t.WorldPosition, t.UniformScale, t.RotationYDegrees, trunkMesh, cone1, cone2, cone3, trunkMat, leafDarkMat, leafMidMat, leafTipMat);
            TreeCount++;
        }

        TileScatterOptions boulderOpts = new()
        {
            Filter = ScatterCellFilter.BoundaryOnly,
            Density = 0.28f,
            CellSize = CellSize,
            SurfaceY = 0.48f,
            PositionJitter = 0.22f,
            MinScale = 0.55f,
            MaxScale = 1.15f,
            VariantCount = 2,
            MinSpacingCells = 2,
        };
        List<TilePlacementEntry> boulders = Tile3DScatterer.Generate(beach, Seed + 303, in boulderOpts);
        Mesh rockMesh = CreateBoulderMesh("CoastalBoulder", 0.65f);
        for (int i = 0; i < boulders.Count; i++)
        {
            TilePlacementEntry b = boulders[i];
            if (land.Get(b.GridX, b.GridY)) continue;
            if (Math.Abs(b.GridX - cx) <= 2 && b.GridY < cy) continue;
            GameObject rock = CreateChildMesh($"Boulder_{i}", rockMesh, cliffMat, b.WorldPosition + new Float3(0f, 0.16f * b.UniformScale, 0f));
            rock.Transform.LocalScale = new Float3(b.UniformScale * 1.15f, b.UniformScale * 0.72f, b.UniformScale);
            rock.Transform.Rotation = Quaternion.RotateY(b.RotationYDegrees * MathF.PI / 180f);
            BoulderCount++;
        }
    }

    private void AddChunkedLayer(string prefix, TileGrid2D grid, TileMeshBuildOptions opts, Material mat)
    {
        List<TileChunkMeshData> chunks = TileMeshBuilder.BuildAllChunks(grid, chunkSize: 16, in opts);
        for (int i = 0; i < chunks.Count; i++)
        {
            if (chunks[i].IsEmpty) continue;
            Mesh mesh = chunks[i].ToEngineMesh($"{prefix}_{chunks[i].ChunkX}_{chunks[i].ChunkY}");
            _ownedMeshes.Add(mesh);
            CreateChildMesh($"{prefix}_{chunks[i].ChunkX}_{chunks[i].ChunkY}", mesh, mat, Float3.Zero);
        }
    }

    private void BuildCrystalObelisk(Float3 pos, Material ruinMat, Material crystalMat)
    {
        Mesh base1 = CreateCylinderMesh("ObeliskBase1", 1.85f, 2.15f, 0.50f, 8);
        Mesh base2 = CreateCylinderMesh("ObeliskBase2", 1.25f, 1.50f, 0.45f, 8);
        Mesh shaft = CreateCylinderMesh("ObeliskShaft", 0.42f, 0.82f, 4.6f, 4);
        Mesh cap = CreateCylinderMesh("ObeliskCap", 0.02f, 0.44f, 0.75f, 4);
        Mesh crystal = CreateOctahedronMesh("ObeliskCrystal", 0.58f, 1.15f);

        CreateChildMesh("Obelisk_Base1", base1, ruinMat, pos);
        CreateChildMesh("Obelisk_Base2", base2, ruinMat, pos + new Float3(0f, 0.50f, 0f));
        CreateChildMesh("Obelisk_Shaft", shaft, ruinMat, pos + new Float3(0f, 0.95f, 0f));
        CreateChildMesh("Obelisk_Cap", cap, ruinMat, pos + new Float3(0f, 5.55f, 0f));
        GameObject cry = CreateChildMesh("Obelisk_Crystal", crystal, crystalMat, pos + new Float3(0f, 7.15f, 0f));
        cry.Transform.Rotation = Quaternion.RotateY(0.45f);

        GameObject lightGo = new("Obelisk_BeaconLight");
        lightGo.SetParent(GameObject!, worldPositionStays: false);
        lightGo.Transform.Position = pos + new Float3(0f, 7.2f, 0f);
        PointLight light = lightGo.AddComponent<PointLight>();
        light.Color = new Color(0.28f, 0.88f, 1.0f, 1f);
        light.Intensity = 4.5f;
        light.Range = 14f;
        _ownedChildren.Add(lightGo);
    }

    private void BuildRuinArch(Float3 pos, Material ruinMat)
    {
        Mesh plinth = CreateBoxMesh("ArchPlinth", 1.25f, 0.45f, 1.25f);
        Mesh pillar = CreateBoxMesh("ArchPillar", 0.88f, 3.2f, 0.88f);
        Mesh capital = CreateBoxMesh("ArchCapital", 1.15f, 0.35f, 1.15f);
        Mesh lintel = CreateBoxMesh("ArchLintel", 5.8f, 0.72f, 1.18f);
        Mesh keystone = CreateBoxMesh("ArchKeystone", 1.2f, 0.65f, 1.32f);

        float halfSpan = 2.05f;
        CreateChildMesh("Arch_PlinthL", plinth, ruinMat, pos + new Float3(-halfSpan, 0.225f, 0f));
        CreateChildMesh("Arch_PlinthR", plinth, ruinMat, pos + new Float3(halfSpan, 0.225f, 0f));
        CreateChildMesh("Arch_PillarL", pillar, ruinMat, pos + new Float3(-halfSpan, 2.05f, 0f));
        CreateChildMesh("Arch_PillarR", pillar, ruinMat, pos + new Float3(halfSpan, 2.05f, 0f));
        CreateChildMesh("Arch_CapL", capital, ruinMat, pos + new Float3(-halfSpan, 3.825f, 0f));
        CreateChildMesh("Arch_CapR", capital, ruinMat, pos + new Float3(halfSpan, 3.825f, 0f));
        CreateChildMesh("Arch_Lintel", lintel, ruinMat, pos + new Float3(0f, 4.36f, 0f));
        CreateChildMesh("Arch_Keystone", keystone, ruinMat, pos + new Float3(0f, 4.92f, 0f));
    }

    private void BuildWatchtower(Float3 pos, Material ruinMat, Material roofMat, Material beaconMat)
    {
        Mesh plinth = CreateCylinderMesh("TowerPlinth", 2.05f, 2.35f, 0.75f, 8);
        Mesh body = CreateCylinderMesh("TowerBody", 1.32f, 1.85f, 5.2f, 8);
        Mesh gallery = CreateCylinderMesh("TowerGallery", 1.95f, 1.68f, 0.55f, 8);
        Mesh lantern = CreateCylinderMesh("TowerLantern", 0.72f, 0.72f, 1.35f, 8);
        Mesh roof = CreateCylinderMesh("TowerRoof", 0.06f, 1.92f, 2.15f, 8);
        Mesh post = CreateBoxMesh("TowerPost", 0.22f, 1.45f, 0.22f);

        CreateChildMesh("Tower_Plinth", plinth, ruinMat, pos);
        CreateChildMesh("Tower_Body", body, ruinMat, pos + new Float3(0f, 0.75f, 0f));
        CreateChildMesh("Tower_Gallery", gallery, ruinMat, pos + new Float3(0f, 5.95f, 0f));
        CreateChildMesh("Tower_Lantern", lantern, beaconMat, pos + new Float3(0f, 6.50f, 0f));
        CreateChildMesh("Tower_Roof", roof, roofMat, pos + new Float3(0f, 7.85f, 0f));

        for (int i = 0; i < 4; i++)
        {
            float a = i * MathF.PI * 0.5f + MathF.PI * 0.25f;
            Float3 offset = new(MathF.Cos(a) * 1.15f, 7.22f, MathF.Sin(a) * 1.15f);
            CreateChildMesh($"Tower_Post{i}", post, ruinMat, pos + offset);
        }

        GameObject lightGo = new("Tower_BeaconLight");
        lightGo.SetParent(GameObject!, worldPositionStays: false);
        lightGo.Transform.Position = pos + new Float3(0f, 7.15f, 0f);
        PointLight light = lightGo.AddComponent<PointLight>();
        light.Color = new Color(1.0f, 0.84f, 0.38f, 1f);
        light.Intensity = 6.0f;
        light.Range = 18f;
        _ownedChildren.Add(lightGo);
    }

    private void BuildPineTree(
        Float3 pos, float scale, float yawDeg,
        Mesh trunkMesh, Mesh c1, Mesh c2, Mesh c3,
        Material trunkMat, Material m1, Material m2, Material m3)
    {
        GameObject root = new("PineTree");
        root.SetParent(GameObject!, worldPositionStays: false);
        root.Transform.Position = pos;
        root.Transform.LocalScale = new Float3(scale, scale, scale);
        root.Transform.Rotation = Quaternion.RotateY(yawDeg * MathF.PI / 180f);
        _ownedChildren.Add(root);

        AttachMesh(root, "Trunk", trunkMesh, trunkMat, Float3.Zero);
        AttachMesh(root, "Crown1", c1, m1, new Float3(0f, 0.85f, 0f));
        AttachMesh(root, "Crown2", c2, m2, new Float3(0f, 1.75f, 0f));
        AttachMesh(root, "Crown3", c3, m3, new Float3(0f, 2.50f, 0f));
    }

    private static (int X, int Y) FindWatchtowerCell(TileGrid2D land, TileGrid2D terrace, int preferredX, int preferredY)
    {
        int bestX = preferredX;
        int bestY = preferredY;
        int bestDist = int.MaxValue;
        for (int y = 0; y < land.Height; y++)
        {
            for (int x = 0; x < land.Width; x++)
            {
                if (!land.Get(x, y) || terrace.Get(x, y)) continue;
                if (land.CountNeighbors4(x, y) < 4) continue;
                int d = (x - preferredX) * (x - preferredX) + (y - preferredY) * (y - preferredY);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestX = x;
                    bestY = y;
                }
            }
        }
        return (bestX, bestY);
    }

    private static float DistSq(int ax, int ay, int bx, int by)
    {
        float dx = ax - bx;
        float dy = ay - by;
        return dx * dx + dy * dy;
    }

    private Material CreateTexturedMaterial(string fileName, Color tint)
    {
        Material mat = new(Shader.LoadDefault(DefaultShader.Standard));
        mat.SetColor("_MainColor", tint);
        if (!string.IsNullOrEmpty(TextureDirectory))
        {
            string fullPath = Path.Combine(TextureDirectory, fileName);
            if (File.Exists(fullPath))
            {
                using FileStream fs = File.OpenRead(fullPath);
                Texture2D tex = Texture2D.FromStream(fs, generateMipmaps: true, srgbSampling: true);
                tex.SetWrapModes(TextureWrap.Repeat, TextureWrap.Repeat);
                mat.SetTexture("_MainTex", tex);
                _ownedTextures.Add(tex);
            }
        }
        _ownedMaterials.Add(mat);
        return mat;
    }

    private Material CreateColoredMaterial(Color color, Texture2D whiteTex)
    {
        Material mat = new(Shader.LoadDefault(DefaultShader.Standard));
        mat.SetColor("_MainColor", color);
        mat.SetTexture("_MainTex", whiteTex);
        _ownedMaterials.Add(mat);
        return mat;
    }

    private GameObject CreateChildMesh(string name, Mesh mesh, Material mat, Float3 localPos)
    {
        GameObject go = new(name);
        go.SetParent(GameObject!, worldPositionStays: false);
        go.Transform.Position = localPos;
        MeshRenderer renderer = go.AddComponent<MeshRenderer>();
        renderer.Mesh = mesh;
        renderer.Material = mat;
        _ownedChildren.Add(go);
        return go;
    }

    private void AttachMesh(GameObject parent, string name, Mesh mesh, Material mat, Float3 localPos)
    {
        GameObject go = new(name);
        go.SetParent(parent, worldPositionStays: false);
        go.Transform.LocalPosition = localPos;
        MeshRenderer renderer = go.AddComponent<MeshRenderer>();
        renderer.Mesh = mesh;
        renderer.Material = mat;
    }

    private Mesh CreatePlaneMesh(string name, float width, float depth, float uvScale)
    {
        float hx = width * 0.5f;
        float hz = depth * 0.5f;
        Mesh mesh = new()
        {
            Name = name,
            Vertices = new[]
            {
                new Float3(-hx, 0f, -hz),
                new Float3(-hx, 0f, hz),
                new Float3(hx, 0f, hz),
                new Float3(hx, 0f, -hz),
            },
            Normals = new[] { Float3.UnitY, Float3.UnitY, Float3.UnitY, Float3.UnitY },
            UV = new[]
            {
                new Float2(0f, 0f),
                new Float2(0f, depth * uvScale),
                new Float2(width * uvScale, depth * uvScale),
                new Float2(width * uvScale, 0f),
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        };
        mesh.RecalculateBounds();
        _ownedMeshes.Add(mesh);
        return mesh;
    }

    private Mesh CreateBoxMesh(string name, float sx, float sy, float sz)
    {
        float hx = sx * 0.5f, hy = sy * 0.5f, hz = sz * 0.5f;
        List<Float3> v = new(24);
        List<Float3> n = new(24);
        List<Float2> uv = new(24);
        List<uint> idx = new(36);
        void Face(Float3 p0, Float3 p1, Float3 p2, Float3 p3, Float3 norm, float u, float w)
        {
            uint b = (uint)v.Count;
            v.Add(p0); v.Add(p1); v.Add(p2); v.Add(p3);
            n.Add(norm); n.Add(norm); n.Add(norm); n.Add(norm);
            uv.Add(new Float2(0, 0)); uv.Add(new Float2(0, w)); uv.Add(new Float2(u, w)); uv.Add(new Float2(u, 0));
            idx.Add(b); idx.Add(b + 1); idx.Add(b + 2); idx.Add(b); idx.Add(b + 2); idx.Add(b + 3);
        }
        Face(new(-hx, hy, -hz), new(-hx, hy, hz), new(hx, hy, hz), new(hx, hy, -hz), new(0, 1, 0), sx * 0.5f, sz * 0.5f);
        Face(new(-hx, -hy, hz), new(-hx, -hy, -hz), new(hx, -hy, -hz), new(hx, -hy, hz), new(0, -1, 0), sx * 0.5f, sz * 0.5f);
        Face(new(-hx, -hy, -hz), new(-hx, hy, -hz), new(hx, hy, -hz), new(hx, -hy, -hz), new(0, 0, -1), sx * 0.5f, sy * 0.5f);
        Face(new(hx, -hy, hz), new(hx, hy, hz), new(-hx, hy, hz), new(-hx, -hy, hz), new(0, 0, 1), sx * 0.5f, sy * 0.5f);
        Face(new(-hx, -hy, hz), new(-hx, hy, hz), new(-hx, hy, -hz), new(-hx, -hy, -hz), new(-1, 0, 0), sz * 0.5f, sy * 0.5f);
        Face(new(hx, -hy, -hz), new(hx, hy, -hz), new(hx, hy, hz), new(hx, -hy, hz), new(1, 0, 0), sz * 0.5f, sy * 0.5f);
        Mesh mesh = new() { Name = name, Vertices = v.ToArray(), Normals = n.ToArray(), UV = uv.ToArray(), Indices = idx.ToArray() };
        mesh.RecalculateBounds();
        _ownedMeshes.Add(mesh);
        return mesh;
    }

    private Mesh CreateCylinderMesh(string name, float topRadius, float bottomRadius, float height, int sides)
    {
        List<Float3> v = new();
        List<Float2> uv = new();
        List<uint> idx = new();
        float step = MathF.PI * 2f / sides;
        for (int i = 0; i < sides; i++)
        {
            float a0 = i * step;
            float a1 = (i + 1) * step;
            float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
            float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
            uint b = (uint)v.Count;
            v.Add(new Float3(c0 * bottomRadius, 0f, s0 * bottomRadius));
            v.Add(new Float3(c0 * topRadius, height, s0 * topRadius));
            v.Add(new Float3(c1 * topRadius, height, s1 * topRadius));
            v.Add(new Float3(c1 * bottomRadius, 0f, s1 * bottomRadius));
            uv.Add(new Float2(i * 0.4f, 0f));
            uv.Add(new Float2(i * 0.4f, height * 0.4f));
            uv.Add(new Float2((i + 1) * 0.4f, height * 0.4f));
            uv.Add(new Float2((i + 1) * 0.4f, 0f));
            idx.Add(b); idx.Add(b + 1); idx.Add(b + 2); idx.Add(b); idx.Add(b + 2); idx.Add(b + 3);

            uint tc = (uint)v.Count;
            v.Add(new Float3(0f, height, 0f));
            v.Add(new Float3(c1 * topRadius, height, s1 * topRadius));
            v.Add(new Float3(c0 * topRadius, height, s0 * topRadius));
            uv.Add(new Float2(0.5f, 0.5f));
            uv.Add(new Float2(0.5f + c1 * 0.5f, 0.5f + s1 * 0.5f));
            uv.Add(new Float2(0.5f + c0 * 0.5f, 0.5f + s0 * 0.5f));
            idx.Add(tc); idx.Add(tc + 1); idx.Add(tc + 2);
        }
        Mesh mesh = new() { Name = name, Vertices = v.ToArray(), UV = uv.ToArray(), Indices = idx.ToArray() };
        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        _ownedMeshes.Add(mesh);
        return mesh;
    }

    private Mesh CreateOctahedronMesh(string name, float radius, float halfHeight)
    {
        Float3 top = new(0f, halfHeight, 0f);
        Float3 bot = new(0f, -halfHeight, 0f);
        Float3[] ring =
        {
            new(radius, 0f, 0f),
            new(0f, 0f, radius),
            new(-radius, 0f, 0f),
            new(0f, 0f, -radius),
        };
        List<Float3> v = new(24);
        List<Float2> uv = new(24);
        List<uint> idx = new(24);
        for (int i = 0; i < 4; i++)
        {
            Float3 a = ring[i];
            Float3 b = ring[(i + 1) % 4];
            uint s = (uint)v.Count;
            v.Add(top); v.Add(b); v.Add(a);
            uv.Add(new(0.5f, 1f)); uv.Add(new(1f, 0f)); uv.Add(new(0f, 0f));
            idx.Add(s); idx.Add(s + 1); idx.Add(s + 2);
            s = (uint)v.Count;
            v.Add(bot); v.Add(a); v.Add(b);
            uv.Add(new(0.5f, 0f)); uv.Add(new(0f, 1f)); uv.Add(new(1f, 1f));
            idx.Add(s); idx.Add(s + 1); idx.Add(s + 2);
        }
        Mesh mesh = new() { Name = name, Vertices = v.ToArray(), UV = uv.ToArray(), Indices = idx.ToArray() };
        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        _ownedMeshes.Add(mesh);
        return mesh;
    }

    private Mesh CreateBoulderMesh(string name, float radius)
    {
        List<Float3> v = new();
        List<Float2> uv = new();
        List<uint> idx = new();
        const int sides = 7;
        DeterministicRng rng = new(707);
        Float3[] low = new Float3[sides];
        Float3[] mid = new Float3[sides];
        for (int i = 0; i < sides; i++)
        {
            float a = i * MathF.PI * 2f / sides;
            float r1 = radius * rng.NextRange(0.82f, 1.15f);
            float r2 = radius * rng.NextRange(0.58f, 0.85f);
            low[i] = new Float3(MathF.Cos(a) * r1, -0.15f, MathF.Sin(a) * r1);
            mid[i] = new Float3(MathF.Cos(a + 0.2f) * r2, radius * rng.NextRange(0.45f, 0.78f), MathF.Sin(a + 0.2f) * r2);
        }
        Float3 apex = new(0f, radius * 0.96f, 0f);
        for (int i = 0; i < sides; i++)
        {
            int j = (i + 1) % sides;
            uint b = (uint)v.Count;
            v.Add(low[i]); v.Add(mid[i]); v.Add(mid[j]); v.Add(low[j]);
            uv.Add(new(i * 0.35f, 0f)); uv.Add(new(i * 0.35f, 0.6f)); uv.Add(new((i + 1) * 0.35f, 0.6f)); uv.Add(new((i + 1) * 0.35f, 0f));
            idx.Add(b); idx.Add(b + 1); idx.Add(b + 2); idx.Add(b); idx.Add(b + 2); idx.Add(b + 3);

            uint t = (uint)v.Count;
            v.Add(apex); v.Add(mid[j]); v.Add(mid[i]);
            uv.Add(new(0.5f, 1f)); uv.Add(new(0.8f, 0.6f)); uv.Add(new(0.2f, 0.6f));
            idx.Add(t); idx.Add(t + 1); idx.Add(t + 2);
        }
        Mesh mesh = new() { Name = name, Vertices = v.ToArray(), UV = uv.ToArray(), Indices = idx.ToArray() };
        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        _ownedMeshes.Add(mesh);
        return mesh;
    }
}
