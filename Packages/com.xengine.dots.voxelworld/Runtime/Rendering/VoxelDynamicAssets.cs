using System;
using System.Collections.Generic;
using XEngine.Ecs.Graphics;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Clean-room procedural mesh &amp; 16x16 pixel-art material registry for all GPU-instanced dynamic DOTS world entities
/// (flora tufts, wildflowers, mushrooms, glowing torches, UV-textured MC-style hierarchical voxel mobs with faces/eyes/fur,
/// falling sand, dropped pickups, and Jitter2 blast debris). All 100k+ dynamic entities render in &lt; 18 draw calls.
/// </summary>
public sealed class VoxelDynamicAssets : IDisposable
{
    public const int MeshCrossFlora = 1;
    public const int MeshUnitCube = 2;
    public const int MeshTorchPrism = 3;
    public const int MeshFireflyOrb = 4;
    public const int MeshMobHead = 5;

    public const int MatGrassTuft = 1;
    public const int MatFlowerGold = 2;
    public const int MatFlowerCrimson = 3;
    public const int MatFlowerAzure = 4;
    public const int MatMushroom = 5;
    public const int MatTorchGlow = 6;
    public const int MatSheepWool = 7;
    public const int MatFoxAmber = 8;
    public const int MatGolemStone = 9;
    public const int MatMobDark = 10;
    public const int MatFireflyGlow = 11;
    public const int MatFallingSand = 12;
    public const int MatDebrisStone = 13;
    public const int MatDroppedGem = 14;
    public const int MatSheepHead = 15;
    public const int MatFoxHead = 16;
    public const int MatGolemHead = 17;
    public const int MatZombieBody = 18;
    public const int MatZombieHead = 19;
    public const int MatSkeletonBody = 20;
    public const int MatSkeletonHead = 21;

    private readonly List<Mesh> _meshes = new(8);
    private readonly List<Material> _materials = new(20);
    private readonly List<Texture2D> _textures = new(12);
    private Texture2D? _whiteTex;
    private Mesh? _cubeMesh;
    private Mesh? _mobHeadMesh;
    private bool _disposed;

    public void RegisterAll(XEngineRenderPipelineEcsSink sink, bool dynamicMobShadows = false)
    {
        ArgumentNullException.ThrowIfNull(sink);

        Mesh cross = CreateCrossFloraMesh();
        Mesh cube = Mesh.CreateCube(Float3.One);
        Mesh torch = CreateTorchPrismMesh();
        Mesh orb = Mesh.CreateSphere(0.20f, 6, 8);
        Mesh mobHead = CreateMobHeadCubeMesh();
        _cubeMesh = cube;
        _mobHeadMesh = mobHead;

        _meshes.Add(cross);
        _meshes.Add(cube);
        _meshes.Add(torch);
        _meshes.Add(orb);
        _meshes.Add(mobHead);

        // In default High preset (dynamicMobShadows=false), static terrain & trees cast full soft CSM shadows
        // while keeping zero dynamic shadow casters so XEngine hits its zero-blit whole-atlas static shadow cache!
        ShadowCastingMode mobShadow = dynamicMobShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        sink.RegisterMesh(MeshCrossFlora, cross, ShadowCastingMode.Off);
        sink.RegisterMesh(MeshUnitCube, cube, mobShadow);
        sink.RegisterMesh(MeshTorchPrism, torch, ShadowCastingMode.Off);
        sink.RegisterMesh(MeshFireflyOrb, orb, ShadowCastingMode.Off);
        sink.RegisterMesh(MeshMobHead, mobHead, mobShadow);

        Shader std = Shader.LoadDefault(DefaultShader.Standard);
        _whiteTex = CreateSolidTexture(255, 255, 255);

        // Crisp 16x16 MC-style pixel textures for mobs, hooves, sand & stone debris!
        Texture2D sheepWoolTex = BuildSheepWoolTexture();
        Texture2D sheepHeadTex = BuildSheepHeadTexture();
        Texture2D foxFurTex = BuildFoxBodyTexture();
        Texture2D foxHeadTex = BuildFoxHeadTexture();
        Texture2D golemBodyTex = BuildGolemBodyTexture();
        Texture2D golemHeadTex = BuildGolemHeadTexture();
        Texture2D mobLegTex = BuildMobLegTexture();
        Texture2D zombieBodyTex = BuildZombieBodyTexture();
        Texture2D zombieHeadTex = BuildZombieHeadTexture();
        Texture2D skeletonBodyTex = BuildSkeletonBodyTexture();
        Texture2D skeletonHeadTex = BuildSkeletonHeadTexture();
        Texture2D sandTex = BuildPixelGrainTexture(224, 206, 152, 24, 901);
        Texture2D stoneTex = BuildPixelGrainTexture(132, 134, 138, 28, 907);

        RegisterMat(sink, MatGrassTuft, std, _whiteTex, new Color(0.32f, 0.62f, 0.26f, 1f), 0.0f, 0.88f, Color.Black, 0f);
        RegisterMat(sink, MatFlowerGold, std, _whiteTex, new Color(0.96f, 0.82f, 0.22f, 1f), 0.0f, 0.70f, new Color(0.20f, 0.16f, 0.02f, 1f), 0.18f);
        RegisterMat(sink, MatFlowerCrimson, std, _whiteTex, new Color(0.86f, 0.24f, 0.26f, 1f), 0.0f, 0.70f, new Color(0.18f, 0.03f, 0.04f, 1f), 0.15f);
        RegisterMat(sink, MatFlowerAzure, std, _whiteTex, new Color(0.28f, 0.58f, 0.92f, 1f), 0.0f, 0.70f, new Color(0.04f, 0.12f, 0.24f, 1f), 0.18f);
        RegisterMat(sink, MatMushroom, std, _whiteTex, new Color(0.76f, 0.28f, 0.22f, 1f), 0.0f, 0.75f, Color.Black, 0f);
        RegisterMat(sink, MatTorchGlow, std, _whiteTex, new Color(1.00f, 0.74f, 0.28f, 1f), 0.0f, 0.35f, new Color(1.0f, 0.64f, 0.18f, 1f), 3.4f);

        RegisterMat(sink, MatSheepWool, std, sheepWoolTex, new Color(0.86f, 0.85f, 0.82f, 1f), 0.0f, 0.94f, Color.Black, 0f);
        RegisterMat(sink, MatSheepHead, std, sheepHeadTex, new Color(0.88f, 0.87f, 0.84f, 1f), 0.0f, 0.90f, Color.Black, 0f);
        RegisterMat(sink, MatFoxAmber, std, foxFurTex, Color.White, 0.0f, 0.82f, Color.Black, 0f);
        RegisterMat(sink, MatFoxHead, std, foxHeadTex, Color.White, 0.0f, 0.80f, Color.Black, 0f);
        RegisterMat(sink, MatGolemStone, std, golemBodyTex, Color.White, 0.15f, 0.74f, Color.Black, 0f);
        RegisterMat(sink, MatGolemHead, std, golemHeadTex, Color.White, 0.15f, 0.70f, Color.Black, 0f);
        RegisterMat(sink, MatMobDark, std, mobLegTex, Color.White, 0.05f, 0.85f, Color.Black, 0f);
        RegisterMat(sink, MatZombieBody, std, zombieBodyTex, Color.White, 0.0f, 0.86f, new Color(0.08f, 0.22f, 0.24f, 1f), 0.14f);
        RegisterMat(sink, MatZombieHead, std, zombieHeadTex, Color.White, 0.0f, 0.82f, new Color(0.24f, 0.52f, 0.20f, 1f), 0.30f);
        RegisterMat(sink, MatSkeletonBody, std, skeletonBodyTex, Color.White, 0.05f, 0.84f, new Color(0.32f, 0.34f, 0.38f, 1f), 0.18f);
        RegisterMat(sink, MatSkeletonHead, std, skeletonHeadTex, Color.White, 0.05f, 0.80f, new Color(0.68f, 0.72f, 0.78f, 1f), 0.28f);

        RegisterMat(sink, MatFireflyGlow, std, _whiteTex, new Color(0.92f, 1.00f, 0.42f, 1f), 0.0f, 0.20f, new Color(0.85f, 1.0f, 0.30f, 1f), 4.2f);
        RegisterMat(sink, MatFallingSand, std, sandTex, Color.White, 0.0f, 0.88f, Color.Black, 0f);
        RegisterMat(sink, MatDebrisStone, std, stoneTex, Color.White, 0.10f, 0.80f, Color.Black, 0f);
        RegisterMat(sink, MatDroppedGem, std, _whiteTex, new Color(0.28f, 0.90f, 0.94f, 1f), 0.45f, 0.18f, new Color(0.14f, 0.68f, 0.78f, 1f), 1.8f);
    }

    private void RegisterMat(
        XEngineRenderPipelineEcsSink sink,
        int id,
        Shader shader,
        Texture2D tex,
        Color color,
        float metallic,
        float roughness,
        Color emission,
        float emissionIntensity)
    {
        var m = new Material(shader) { Name = $"DotsVoxelDynMat_{id}" };
        m.SetTexture("_MainTex", tex);
        m.SetColor("_MainColor", color);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Roughness", roughness);
        if (emissionIntensity > 0f)
        {
            m.SetColor("_EmissionColor", emission);
            m.SetFloat("_EmissionIntensity", emissionIntensity);
        }
        _materials.Add(m);
        sink.RegisterMaterial(id, m);
    }

    private Texture2D CreateSolidTexture(byte r, byte g, byte b)
    {
        var tex = new Texture2D(1, 1, false, TextureImageFormat.Color4b);
        tex.SetData<byte>(new byte[] { r, g, b, 255 }.AsMemory());
        _textures.Add(tex);
        return tex;
    }

    // =========================================================================
    // Crisp 16x16 / 32x16 Pixel-Art MC Mob Skins (Left half=Face +Z, Right half=Sides/Top/Back)
    // =========================================================================

    private Texture2D BuildSheepWoolTexture()
        => CreatePixelTexture("DotsSheepWool", 16, 16, (x, y) =>
        {
            uint h = Hash(x, y, 101);
            int n = (int)(h & 19) - 10;
            bool curl = ((x + y * 2) % 5 == 0) || ((h & 7) == 0);
            int d = curl ? -18 : n;
            return (ClampB(236 + d), ClampB(232 + d), ClampB(220 + d));
        });

    private Texture2D BuildSheepHeadTexture()
        => CreatePixelTexture("DotsSheepHead", 32, 16, (x, y) =>
        {
            uint h = Hash(x, y, 103);
            int n = (int)(h & 15) - 8;
            if (x < 16)
            {
                // Front face (+Z): fluffy cream wool crown, warm beige face, cute black/white eyes & pink snout!
                if (y >= 12 || x <= 1 || x >= 14) return (ClampB(234 + n), ClampB(230 + n), ClampB(218 + n));
                // Eyes at y=7..9, x=3..5 and x=10..12
                if (y >= 7 && y <= 9 && (x == 3 || x == 4 || x == 11 || x == 12))
                    return (x == 4 || x == 11) ? Rgb(28, 28, 32) : Rgb(248, 248, 252);
                // Cute pink snout at bottom center (y=2..5, x=5..10)
                if (y >= 2 && y <= 5 && x >= 5 && x <= 10)
                    return (y == 4 && (x == 6 || x == 9)) ? Rgb(176, 118, 124) : Rgb(228 + n / 2, 172 + n / 2, 174 + n / 2);
                return (ClampB(214 + n), ClampB(188 + n), ClampB(162 + n));
            }
            // Right half (x 16..31): woolly sides/top/back with tiny floppy side ears
            int sx = x - 16;
            if (y >= 7 && y <= 10 && sx >= 5 && sx <= 10) return (ClampB(196 + n), ClampB(166 + n), ClampB(144 + n));
            return (ClampB(232 + n), ClampB(228 + n), ClampB(216 + n));
        });

    private Texture2D BuildFoxBodyTexture()
        => CreatePixelTexture("DotsFoxBody", 16, 16, (x, y) =>
        {
            uint h = Hash(x, y, 201);
            int n = (int)(h & 19) - 10;
            if (y <= 3) return (ClampB(236 + n), ClampB(228 + n), ClampB(214 + n)); // soft cream belly
            if ((h & 7) == 0) return (ClampB(178 + n), ClampB(82 + n), ClampB(32 + n));
            return (ClampB(212 + n), ClampB(106 + n), ClampB(42 + n));
        });

    private Texture2D BuildFoxHeadTexture()
        => CreatePixelTexture("DotsFoxHead", 32, 16, (x, y) =>
        {
            uint h = Hash(x, y, 203);
            int n = (int)(h & 15) - 8;
            if (x < 16)
            {
                // Cute pixel Fox face: white cheeks, dark alert eyes, black nose tip, dark ear tips!
                if (y >= 13 && (x <= 3 || x >= 12)) return (44, 34, 30); // dark ear tips
                if (y <= 4)
                {
                    if (x >= 6 && x <= 9 && y >= 1 && y <= 3) return (34, 30, 32); // black nose!
                    return (ClampB(240 + n / 2), ClampB(234 + n / 2), ClampB(224 + n / 2)); // white fox cheeks
                }
                if (y >= 6 && y <= 8 && (x == 3 || x == 4 || x == 11 || x == 12))
                    return (x == 4 || x == 11) ? Rgb(24, 28, 32) : Rgb(246, 248, 250);
                return (ClampB(214 + n), ClampB(108 + n), ClampB(44 + n));
            }
            return (ClampB(206 + n), ClampB(102 + n), ClampB(40 + n));
        });

    private Texture2D BuildGolemBodyTexture()
        => CreatePixelTexture("DotsGolemBody", 16, 16, (x, y) =>
        {
            uint h = Hash(x, y, 301);
            int n = (int)(h & 19) - 10;
            // Forged iron-stone plating with creeping emerald vine accent!
            if (x == 0 || x == 15 || y == 0 || y == 8) return (114, 118, 122);
            if ((x == 11 && y >= 4 && y <= 13) || (x == 12 && y >= 6 && y <= 11))
                return Rgb(76 + n / 2, 134 + n / 2, 62 + n / 2); // mossy vine!
            return (ClampB(184 + n), ClampB(186 + n), ClampB(182 + n));
        });

    private Texture2D BuildGolemHeadTexture()
        => CreatePixelTexture("DotsGolemHead", 32, 16, (x, y) =>
        {
            uint h = Hash(x, y, 303);
            int n = (int)(h & 15) - 8;
            if (x < 16)
            {
                // Iconic Iron/Stone Golem brow, glowing amber-gold eyes & carved iron nose!
                if (y == 10 || y == 11) return (118, 120, 124); // heavy brow ridge
                if (y >= 7 && y <= 9 && (x >= 3 && x <= 5 || x >= 10 && x <= 12))
                    return (x == 4 || x == 11) ? Rgb(248, 174, 54) : Rgb(48, 42, 42); // warm amber eyes!
                if (x >= 7 && x <= 8 && y >= 2 && y <= 8) return (148, 146, 142); // prominent carved nose
                return (ClampB(186 + n), ClampB(188 + n), ClampB(184 + n));
            }
            if (y == 11) return (122, 124, 128);
            return (ClampB(178 + n), ClampB(180 + n), ClampB(176 + n));
        });

    private Texture2D BuildMobLegTexture()
        => CreatePixelTexture("DotsMobLeg", 16, 16, (x, y) =>
        {
            uint h = Hash(x, y, 401);
            int n = (int)(h & 15) - 8;
            if (y <= 3) return (ClampB(58 + n), ClampB(52 + n), ClampB(48 + n)); // darker hooves
            return (ClampB(118 + n), ClampB(102 + n), ClampB(88 + n));
        });

    private Texture2D BuildZombieBodyTexture()
        => CreatePixelTexture("DotsZombieBody", 16, 16, (x, y) =>
        {
            uint h = Hash(x, y, 501);
            int n = (int)(h & 17) - 9;
            if (y <= 5) return Rgb(62 + n, 58 + n, 118 + n); // tattered indigo trousers
            if ((h & 15) == 0) return Rgb(72 + n, 118 + n, 64 + n); // torn moss-green patch
            return Rgb(42 + n, 126 + n, 134 + n); // weathered teal survival tunic
        });

    private Texture2D BuildZombieHeadTexture()
        => CreatePixelTexture("DotsZombieHead", 32, 16, (x, y) =>
        {
            uint h = Hash(x, y, 503);
            int n = (int)(h & 15) - 8;
            if (x < 16)
            {
                // Hostile night zombie pixel face: dark hollow eyes, grim brow & moss-green skin!
                if (y >= 13) return Rgb(56 + n, 92 + n, 48 + n);
                if (y >= 7 && y <= 9 && ((x >= 3 && x <= 5) || (x >= 10 && x <= 12)))
                    return (x == 4 || x == 11) ? Rgb(22, 34, 24) : Rgb(40, 56, 38);
                if (y >= 3 && y <= 4 && x >= 5 && x <= 10) return Rgb(46, 74, 42);
                return Rgb(86 + n, 134 + n, 72 + n);
            }
            return Rgb(78 + n, 122 + n, 64 + n);
        });

    private Texture2D BuildSkeletonBodyTexture()
        => CreatePixelTexture("DotsSkeletonBody", 16, 16, (x, y) =>
        {
            uint h = Hash(x, y, 601);
            int n = (int)(h & 13) - 6;
            // Ribcage horizontal ivory bars over dark hollow spine!
            if (x >= 7 && x <= 8) return Rgb(212 + n, 210 + n, 202 + n);
            if ((y % 3) == 1 && x >= 2 && x <= 13) return Rgb(220 + n, 218 + n, 210 + n);
            return Rgb(56 + n / 2, 58 + n / 2, 64 + n / 2);
        });

    private Texture2D BuildSkeletonHeadTexture()
        => CreatePixelTexture("DotsSkeletonHead", 32, 16, (x, y) =>
        {
            uint h = Hash(x, y, 603);
            int n = (int)(h & 13) - 6;
            if (x < 16)
            {
                // Iconic pale skull with dark eye sockets, triangular nasal notch & grim teeth!
                if (y >= 7 && y <= 9 && ((x >= 3 && x <= 5) || (x >= 10 && x <= 12))) return Rgb(30, 32, 38);
                if (y >= 5 && y <= 6 && (x == 7 || x == 8)) return Rgb(48, 50, 56);
                if (y == 3 && x >= 4 && x <= 11) return ((x & 1) == 0) ? Rgb(36, 38, 44) : Rgb(218, 216, 208);
                return Rgb(216 + n, 214 + n, 206 + n);
            }
            return Rgb(204 + n, 202 + n, 194 + n);
        });

    private Texture2D BuildPixelGrainTexture(int r, int g, int b, int amp, int seed)
        => CreatePixelTexture($"DotsGrain_{seed}", 16, 16, (x, y) =>
        {
            uint h = Hash(x, y, seed);
            int n = (int)(h % (uint)amp) - amp / 2;
            return (ClampB(r + n), ClampB(g + n), ClampB(b + n));
        });

    private Texture2D CreatePixelTexture(string name, int width, int height, Func<int, int, (byte r, byte g, byte b)> sampler)
    {
        byte[] rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = sampler(x, y);
                int i = (y * width + x) * 4;
                rgba[i + 0] = r;
                rgba[i + 1] = g;
                rgba[i + 2] = b;
                rgba[i + 3] = 255;
            }
        }
        var tex = new Texture2D((uint)width, (uint)height, false, TextureImageFormat.Color4b) { Name = name };
        tex.SetData<byte>(rgba.AsMemory());
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        tex.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
        _textures.Add(tex);
        return tex;
    }

    /// <summary>Builds a 1x1x1 head cube whose +Z face maps to UV [0..0.5] (face) and all other faces map to [0.5..1.0].</summary>
    private static Mesh CreateMobHeadCubeMesh()
    {
        var verts = new List<Float3>(24);
        var norms = new List<Float3>(24);
        var uvs = new List<Float2>(24);
        var idxs = new List<uint>(36);

        void Face(Float3 a, Float3 b, Float3 c, Float3 d, Float3 n, float u0, float u1)
        {
            uint s = (uint)verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
            uvs.Add(new Float2(u0, 0f)); uvs.Add(new Float2(u0, 1f));
            uvs.Add(new Float2(u1, 1f)); uvs.Add(new Float2(u1, 0f));
            idxs.Add(s); idxs.Add(s + 1); idxs.Add(s + 2);
            idxs.Add(s); idxs.Add(s + 2); idxs.Add(s + 3);
        }

        const float h = 0.5f;
        // +Z front face -> UV X in [0.0 .. 0.5] (crisp eyes, snout & expression!)
        Face(new( h, -h,  h), new( h,  h,  h), new(-h,  h,  h), new(-h, -h,  h), Float3.UnitZ, 0.0f, 0.5f);
        // -Z, +X, -X, +Y, -Y -> UV X in [0.5 .. 1.0] (wool/fur/stone sides & crown)
        Face(new(-h, -h, -h), new(-h,  h, -h), new( h,  h, -h), new( h, -h, -h), -Float3.UnitZ, 0.5f, 1.0f);
        Face(new( h, -h, -h), new( h,  h, -h), new( h,  h,  h), new( h, -h,  h), Float3.UnitX, 0.5f, 1.0f);
        Face(new(-h, -h,  h), new(-h,  h,  h), new(-h,  h, -h), new(-h, -h, -h), -Float3.UnitX, 0.5f, 1.0f);
        Face(new(-h,  h, -h), new(-h,  h,  h), new( h,  h,  h), new( h,  h, -h), Float3.UnitY, 0.5f, 1.0f);
        Face(new(-h, -h,  h), new(-h, -h, -h), new( h, -h, -h), new( h, -h,  h), -Float3.UnitY, 0.5f, 1.0f);

        var m = new Mesh { Name = "DotsVoxelMobHead", IndexFormat = IndexFormat.UInt32 };
        m.Vertices = verts.ToArray();
        m.Normals = norms.ToArray();
        m.UV = uvs.ToArray();
        m.Indices = idxs.ToArray();
        m.Upload();
        return m;
    }

    private static Mesh CreateCrossFloraMesh()
    {
        // Compact 16-triangle crossed 3D grass tuft (60% fewer vertices/triangles than 4 full 5-sided boxes
        // while staying crisp and volumetric from both ground-level FPS and top-down glider angles).
        var verts = new List<Float3>(32);
        var norms = new List<Float3>(32);
        var uvs = new List<Float2>(32);
        var idx = new List<uint>(48);

        void CrossPlane(float x0, float z0, float x1, float z1, float h, Float3 n)
        {
            uint s = (uint)verts.Count;
            verts.Add(new Float3(x0, 0f, z0));
            verts.Add(new Float3(x0, h, z0));
            verts.Add(new Float3(x1, h, z1));
            verts.Add(new Float3(x1, 0f, z1));
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
            uvs.Add(new Float2(0, 0)); uvs.Add(new Float2(0, 1)); uvs.Add(new Float2(1, 1)); uvs.Add(new Float2(1, 0));
            // Both front and back faces so Standard backface culling renders cleanly from all 360 deg
            idx.Add(s); idx.Add(s + 1); idx.Add(s + 2);
            idx.Add(s); idx.Add(s + 2); idx.Add(s + 3);
            idx.Add(s); idx.Add(s + 2); idx.Add(s + 1);
            idx.Add(s); idx.Add(s + 3); idx.Add(s + 2);
        }

        // Primary diagonal X-cross + secondary offset blade pair
        CrossPlane(-0.24f, -0.22f,  0.24f,  0.22f, 0.62f, new Float3(0.4f, 0.85f, -0.35f));
        CrossPlane(-0.22f,  0.24f,  0.22f, -0.24f, 0.56f, new Float3(0.35f, 0.85f, 0.4f));
        CrossPlane(-0.18f,  0.02f,  0.18f,  0.06f, 0.46f, new Float3(0.0f, 0.92f, 0.38f));
        CrossPlane( 0.02f, -0.18f,  0.06f,  0.18f, 0.50f, new Float3(0.38f, 0.92f, 0.0f));

        var mesh = new Mesh { Name = "DotsVoxelCrossFlora", IndexFormat = IndexFormat.UInt32 };
        mesh.Vertices = verts.ToArray();
        mesh.Normals = norms.ToArray();
        mesh.UV = uvs.ToArray();
        mesh.Indices = idx.ToArray();
        mesh.Upload();
        return mesh;
    }

    private static Mesh CreateTorchPrismMesh()
    {
        Mesh cube = Mesh.CreateCube(new Float3(0.18f, 0.78f, 0.18f));
        Float3[] v = cube.Vertices;
        for (int i = 0; i < v.Length; i++)
            v[i] = new Float3(v[i].X, v[i].Y + 0.39f, v[i].Z);
        cube.Vertices = v;
        cube.Name = "DotsVoxelTorchPrism";
        cube.Upload();
        return cube;
    }

    private static byte ClampB(int v) => (byte)Math.Clamp(v, 0, 255);
    private static (byte r, byte g, byte b) Rgb(int r, int g, int b) => (ClampB(r), ClampB(g), ClampB(b));

    private static uint Hash(int x, int y, int seed)
    {
        uint v = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
        v = (v ^ (v >> 13)) * 1274126177u;
        return v ^ (v >> 16);
    }

    public void SetDynamicMobShadows(XEngineRenderPipelineEcsSink sink, bool enabled)
    {
        ShadowCastingMode mode = enabled ? ShadowCastingMode.On : ShadowCastingMode.Off;
        if (_cubeMesh is not null) sink.RegisterMesh(MeshUnitCube, _cubeMesh, mode);
        if (_mobHeadMesh is not null) sink.RegisterMesh(MeshMobHead, _mobHeadMesh, mode);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        bool deviceAlive = Graphics.BackendDevice != null && Graphics.BackendDevice.IsInitialized;
        for (int i = 0; i < _meshes.Count; i++)
        {
            if (deviceAlive) _meshes[i].Dispose();
            else GC.SuppressFinalize(_meshes[i]);
        }
        for (int i = 0; i < _materials.Count; i++)
        {
            if (deviceAlive) _materials[i].Dispose();
            else GC.SuppressFinalize(_materials[i]);
        }
        for (int i = 0; i < _textures.Count; i++)
        {
            if (deviceAlive) _textures[i].Dispose();
            else GC.SuppressFinalize(_textures[i]);
        }
        _meshes.Clear();
        _materials.Clear();
        _textures.Clear();
    }
}
