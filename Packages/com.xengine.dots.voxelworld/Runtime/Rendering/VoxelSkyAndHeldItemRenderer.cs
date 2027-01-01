using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>First-person held item / tool viewmodel options rendered in bottom-right camera view.</summary>
public enum VoxelHeldItemKind : byte
{
    None = 0,
    DiamondPickaxe = 1,
    Torch = 2,
    WaterBucket = 3,
    Lantern = 4,
    BlockCube = 5,
    DiamondSword = 6,
    Bread = 7,
}

/// <summary>
/// Zero-GameObject, 0 B/frame steady-state MC-style sky and first-person held viewmodel renderer
/// attached to <see cref="RenderPipeline.OnCollectAdditionalRenderables"/>:
/// orbiting blocky Sun &amp; Moon, twinkling night Starfield, drifting 3D voxel Cloud layer,
/// and procedural multi-part 3D first-person held tools/items (Diamond Pickaxe, Glowing Torch,
/// Water Bucket, Lantern, and Block Cube) with walk bob and dig/place swing animation.
/// </summary>
public sealed class VoxelSkyAndHeldItemRenderer : IDisposable
{
    private readonly List<Mesh> _ownedMeshes = new(12);
    private readonly List<Material> _ownedMaterials = new(12);
    private readonly List<Texture2D> _ownedTextures = new(12);
    private Texture2D? _whiteTex;
    private Texture2D? _paletteTex;
    private Texture2D? _torchEmitPaletteTex;

    private SkyElementRenderable? _skyDomeRenderable;
    private SkyElementRenderable? _sunRenderable;
    private SkyElementRenderable? _sunHaloRenderable;
    private SkyElementRenderable? _moonRenderable;
    private SkyElementRenderable? _starsRenderable;
    private SkyElementRenderable? _cloudsRenderable;
    private SkyElementRenderable? _heldItemRenderable;

    private Material? _skyDomeMat;
    private Material? _sunMat;
    private Material? _sunHaloMat;
    private Material? _moonMat;
    private Material? _starsMat;
    private Material? _cloudsMat;
    private Material? _heldToolMat;
    private Material? _heldTorchMat;

    private Mesh? _pickaxeMesh;
    private Mesh? _torchMesh;
    private Mesh? _bucketMesh;
    private Mesh? _lanternMesh;
    private Mesh? _blockMesh;
    private Mesh? _swordMesh;
    private Mesh? _breadMesh;

    private bool _attached;
    private bool _disposed;
    private float _elapsed;
    private int _lastCloudToneBucket = -1;

    public bool ShowSkyElements { get; set; } = true;
    public bool ShowClouds { get; set; } = true;
    public bool ShowHeldItem { get; set; }
    public VoxelHeldItemKind HeldItem { get; set; } = VoxelHeldItemKind.DiamondPickaxe;
    public float SwingProgress { get; set; }
    public float WalkBobPhase { get; set; }

    public void InitializeGpuResources()
    {
        if (_whiteTex is not null || _disposed) return;

        Shader std = Shader.LoadDefault(DefaultShader.Standard);
        Shader unlit = Shader.LoadDefault(DefaultShader.Unlit);
        _whiteTex = new Texture2D(1, 1, false, TextureImageFormat.Color4b);
        _whiteTex.SetData<byte>(new byte[] { 255, 255, 255, 255 }.AsMemory());

        _paletteTex = CreateItemPaletteTexture();
        _torchEmitPaletteTex = CreateTorchEmissionPaletteTexture();

        // 0. Atmospheric Rayleigh/Mie Sky Dome (Zenith -> Horizon -> Sun Glow -> Procedural Stars!)
        Mesh skyDomeMesh = Mesh.CreateSphere(1f, 16, 24);
        skyDomeMesh.Name = "DotsVoxelSkyDomeMesh";
        _ownedMeshes.Add(skyDomeMesh);
        _skyDomeMat = DotsVoxelShaderLibrary.CreateSkyDomeMaterial();
        _ownedMaterials.Add(_skyDomeMat);
        _skyDomeRenderable = new SkyElementRenderable(skyDomeMesh, _skyDomeMat);

        // 1. Blocky MC Sun & warm HDR halo (pure Unlit shader so Sun blooms softly in HDR!)
        Mesh sunQuad = Mesh.CreateCube(new Float3(1f, 1f, 0.08f));
        sunQuad.Name = "DotsVoxelSunQuad";
        _ownedMeshes.Add(sunQuad);

        _sunMat = CreateUnlitMat("DotsVoxelSunMat", unlit, _whiteTex, new Color(1.65f, 1.52f, 1.05f, 1f));
        _sunHaloMat = CreateUnlitMat("DotsVoxelSunHaloMat", unlit, _whiteTex, new Color(1.35f, 1.02f, 0.56f, 1f));
        _sunRenderable = new SkyElementRenderable(sunQuad, _sunMat);
        _sunHaloRenderable = new SkyElementRenderable(sunQuad, _sunHaloMat);

        // 2. Blocky MC Moon (luminous silver-blue HDR Unlit)
        _moonMat = CreateUnlitMat("DotsVoxelMoonMat", unlit, _whiteTex, new Color(1.22f, 1.32f, 1.55f, 1f));
        _moonRenderable = new SkyElementRenderable(sunQuad, _moonMat);

        // 3. Night Starfield (single static 280-star dome mesh, crisp Unlit starlight)
        Mesh starMesh = BuildStarfieldMesh(280, radius: 560f);
        _ownedMeshes.Add(starMesh);
        _starsMat = CreateUnlitMat("DotsVoxelStarsMat", unlit, _whiteTex, new Color(1.15f, 1.22f, 1.35f, 1f));
        _starsRenderable = new SkyElementRenderable(starMesh, _starsMat);

        // 4. Drifting 3D Blocky Voxel Cloud Layer (warm sunlit top & cool shadowed underside!)
        Mesh cloudMesh = Build3DCloudLayerMesh();
        _ownedMeshes.Add(cloudMesh);
        _cloudsMat = CreateEmissiveMat("DotsVoxelCloudsMat", std, _whiteTex,
            new Color(0.96f, 0.97f, 1.00f, 1f), CreateSolidTex(220, 228, 240), 0.30f);
        _cloudsRenderable = new SkyElementRenderable(cloudMesh, _cloudsMat);

        // 5. Procedural 3D First-Person Held Item Meshes (palette-mapped crisp voxel tools)
        _pickaxeMesh = BuildDiamondPickaxeMesh();
        _torchMesh = BuildHeldTorchMesh();
        _bucketMesh = BuildWaterBucketMesh();
        _lanternMesh = BuildHeldLanternMesh();
        _blockMesh = BuildHeldBlockMesh();
        _swordMesh = BuildDiamondSwordMesh();
        _breadMesh = BuildHeldBreadMesh();
        _ownedMeshes.Add(_pickaxeMesh);
        _ownedMeshes.Add(_torchMesh);
        _ownedMeshes.Add(_bucketMesh);
        _ownedMeshes.Add(_lanternMesh);
        _ownedMeshes.Add(_blockMesh);
        _ownedMeshes.Add(_swordMesh);
        _ownedMeshes.Add(_breadMesh);

        _heldToolMat = CreateEmissiveMat("DotsVoxelHeldToolMat", std, _paletteTex,
            new Color(1.0f, 1.0f, 1.0f, 1f), _paletteTex, 0.35f);
        _heldTorchMat = CreateEmissiveMat("DotsVoxelHeldTorchMat", std, _paletteTex,
            new Color(1.0f, 1.0f, 1.0f, 1f), _torchEmitPaletteTex, 2.6f);
        _heldItemRenderable = new SkyElementRenderable(_pickaxeMesh, _heldToolMat);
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

    /// <summary>Updates atmospheric Rayleigh/Mie sky dome parameters.</summary>
    public void UpdateSkyDomeColors(
        Color zenithColor,
        Color horizonColor,
        Color groundColor,
        Float3 sunDirection,
        float dayFactor,
        Color sunGlowColor,
        Float3 moonDirection,
        float nightFactor)
    {
        if (_skyDomeMat is null) return;
        DotsVoxelShaderLibrary.ApplySkyDomeUniforms(
            _skyDomeMat, zenithColor, horizonColor, groundColor,
            sunDirection, dayFactor, sunGlowColor, moonDirection, nightFactor);
    }

    /// <summary>Updates SkyDome, Sun/Moon orbit, Star visibility, 3D Cloud drift, and Held Item camera pose with 0 B allocation.</summary>
    public void Update(Camera? camera, Float3 sunDirection, float dayFactor, float dt)
    {
        if (_disposed || _whiteTex is null || camera is null) return;

        _elapsed += dt;
        Float3 camPos = camera.Transform.Position;
        Float3 camFwd = Float3.Normalize(camera.Transform.Forward);
        Float3 camRight = Float3.Normalize(camera.Transform.Right);
        Float3 camUp = Float3.Normalize(camera.Transform.Up);

        if (_skyDomeRenderable != null)
        {
            _skyDomeRenderable.Enabled = ShowSkyElements;
            if (ShowSkyElements)
                _skyDomeRenderable.SetTransform(camPos, Float4x4.CreateTranslation(camPos), 1e6f);
        }

        Float3 sunDir = Float3.Normalize(sunDirection);
        // Place blocky Sun clearly in forward-upper sky arc (descending toward golden sunset horizon) & Moon high at night!
        Float3 sunSkyDir = Float3.Normalize(new Float3(sunDir.X * 0.75f + 0.28f, Math.Clamp(dayFactor * 0.42f + 0.06f, 0.12f, 0.48f), 0.78f));
        Float3 sunPos = camPos + sunSkyDir * 520f;
        Float3 moonDir = Float3.Normalize(new Float3(-sunDir.X * 0.45f + 0.18f, MathF.Max(0.28f, 0.50f - dayFactor * 0.20f), 0.82f));
        Float3 moonPos = camPos + moonDir * 520f;

        bool sunVisible = ShowSkyElements && dayFactor > 0.24f;
        bool nightVisible = ShowSkyElements && dayFactor < 0.52f;

        if (_sunRenderable != null && _sunHaloRenderable != null)
        {
            _sunRenderable.Enabled = sunVisible;
            _sunHaloRenderable.Enabled = sunVisible;
            if (sunVisible)
            {
                Float4x4 sunMat = CreateBillboardMatrix(sunPos, camPos, 46f, 46f, 2f);
                Float4x4 haloMat = CreateBillboardMatrix(sunPos + sunDir * 2f, camPos, 66f, 66f, 1f);
                _sunRenderable.SetTransform(sunPos, sunMat, 80f);
                _sunHaloRenderable.SetTransform(sunPos, haloMat, 90f);
            }
        }

        if (_moonRenderable != null)
        {
            _moonRenderable.Enabled = nightVisible;
            if (nightVisible)
            {
                Float4x4 moonMat = CreateBillboardMatrix(moonPos, camPos, 38f, 38f, 2f);
                _moonRenderable.SetTransform(moonPos, moonMat, 70f);
            }
        }

        if (_starsRenderable != null)
        {
            _starsRenderable.Enabled = nightVisible;
            if (nightVisible)
            {
                Float4x4 starXform = Float4x4.CreateTranslation(camPos);
                _starsRenderable.SetTransform(camPos, starXform, 700f);
            }
        }

        if (_cloudsRenderable is not null && _cloudsMat is not null)
        {
            _cloudsRenderable.Enabled = ShowClouds;
            if (ShowClouds)
            {
                // Snap cloud blanket to 64-block world grid + smooth wind drift so clouds stretch infinitely.
                float snapX = MathF.Floor(camPos.X / 64f) * 64f;
                float snapZ = MathF.Floor(camPos.Z / 64f) * 64f;
                float driftX = (_elapsed * 2.4f) % 64f;
                Float3 cloudOrigin = new(snapX + driftX, 118f, snapZ);
                _cloudsRenderable.SetTransform(cloudOrigin, Float4x4.CreateTranslation(cloudOrigin), 460f);

                // Shift cloud tint & emission ONLY when day/sunset/night tone bucket changes (0 material churn per frame!).
                int toneBucket = dayFactor > 0.50f ? 2 : (dayFactor > 0.28f ? 1 : 0);
                if (toneBucket != _lastCloudToneBucket)
                {
                    _lastCloudToneBucket = toneBucket;
                    Color cloudTint = toneBucket == 2
                        ? new Color(0.86f, 0.89f, 0.94f, 1f)
                        : (toneBucket == 1
                            ? new Color(0.92f, 0.66f, 0.50f, 1f)
                            : new Color(0.20f, 0.26f, 0.40f, 1f));
                    _cloudsMat.SetColor("_MainColor", cloudTint);
                    _cloudsMat.SetFloat("_EmissionIntensity", toneBucket == 2 ? 0.12f : (toneBucket == 1 ? 0.08f : 0.02f));
                }
            }
        }

        // First-person held 3D item viewmodel in bottom-right corner of camera frustum
        if (_heldItemRenderable != null)
        {
            bool showHeld = ShowHeldItem && HeldItem != VoxelHeldItemKind.None;
            _heldItemRenderable.Enabled = showHeld;
            if (showHeld)
            {
                Mesh mesh = HeldItem switch
                {
                    VoxelHeldItemKind.DiamondPickaxe => _pickaxeMesh!,
                    VoxelHeldItemKind.DiamondSword => _swordMesh!,
                    VoxelHeldItemKind.Bread => _breadMesh!,
                    VoxelHeldItemKind.Torch => _torchMesh!,
                    VoxelHeldItemKind.WaterBucket => _bucketMesh!,
                    VoxelHeldItemKind.Lantern => _lanternMesh!,
                    _ => _blockMesh!,
                };
                Material mat = (HeldItem == VoxelHeldItemKind.Torch || HeldItem == VoxelHeldItemKind.Lantern)
                    ? _heldTorchMat!
                    : _heldToolMat!;
                _heldItemRenderable.SetMeshAndMaterial(mesh, mat);

                float bobX = MathF.Sin(WalkBobPhase) * 0.018f;
                float bobY = MathF.Abs(MathF.Cos(WalkBobPhase)) * 0.020f;
                float swingArc = MathF.Sin(Math.Clamp(SwingProgress, 0f, 1f) * MathF.PI);

                // Safe distance inside NearClipPlane (0.25) so item never clips.
                Float3 itemPos = camPos
                    + camFwd * (0.68f - swingArc * 0.14f)
                    + camRight * (0.37f + bobX - swingArc * 0.10f)
                    + camUp * (-0.28f - bobY + swingArc * 0.08f);

                // Orient item ergonomically in first-person right hand
                float yawOff = HeldItem == VoxelHeldItemKind.DiamondPickaxe ? -0.58f : -0.32f;
                float pitchOff = (HeldItem == VoxelHeldItemKind.Torch ? 0.24f : 0.18f) + swingArc * 0.65f;
                float rollOff = HeldItem == VoxelHeldItemKind.DiamondPickaxe ? 0.22f : 0.08f;

                Float3 r = camRight;
                Float3 u = camUp;
                Float3 f = camFwd;

                // Apply local yaw, pitch, roll rotations onto camera basis
                RotateBasis(ref r, ref f, yawOff);
                RotateBasis(ref u, ref f, pitchOff);
                RotateBasis(ref r, ref u, rollOff);

                float scale = HeldItem switch
                {
                    VoxelHeldItemKind.DiamondPickaxe or VoxelHeldItemKind.DiamondSword => 0.34f,
                    VoxelHeldItemKind.Torch => 0.32f,
                    VoxelHeldItemKind.WaterBucket => 0.24f,
                    VoxelHeldItemKind.Lantern => 0.26f,
                    VoxelHeldItemKind.Bread => 0.25f,
                    _ => 0.22f,
                };

                var xform = new Float4x4(
                    new Float4(r * scale, 0f),
                    new Float4(u * scale, 0f),
                    new Float4(f * scale, 0f),
                    new Float4(itemPos, 1f));
                _heldItemRenderable.SetTransform(itemPos, xform, 2.5f);
            }
        }
    }

    private static void RotateBasis(ref Float3 a, ref Float3 b, float rad)
    {
        float c = MathF.Cos(rad);
        float s = MathF.Sin(rad);
        Float3 na = a * c + b * s;
        Float3 nb = -a * s + b * c;
        a = na;
        b = nb;
    }

    private static Float4x4 CreateBillboardMatrix(Float3 pos, Float3 camPos, float sx, float sy, float sz)
    {
        Float3 toCam = Float3.Normalize(camPos - pos);
        Float3 refUp = MathF.Abs(toCam.Y) > 0.95f ? Float3.UnitX : Float3.UnitY;
        Float3 right = Float3.Normalize(Float3.Cross(refUp, toCam));
        Float3 up = Float3.Normalize(Float3.Cross(toCam, right));
        return new Float4x4(
            new Float4(right * sx, 0f),
            new Float4(up * sy, 0f),
            new Float4(toCam * sz, 0f),
            new Float4(pos, 1f));
    }

    private void CollectIntoPipeline(Scene scene, Camera camera, List<IRenderable> destination)
    {
        if (_skyDomeRenderable is { Enabled: true }) destination.Add(_skyDomeRenderable);
        if (_sunHaloRenderable is { Enabled: true }) destination.Add(_sunHaloRenderable);
        if (_sunRenderable is { Enabled: true }) destination.Add(_sunRenderable);
        if (_moonRenderable is { Enabled: true }) destination.Add(_moonRenderable);
        if (_starsRenderable is { Enabled: true }) destination.Add(_starsRenderable);
        if (_cloudsRenderable is { Enabled: true }) destination.Add(_cloudsRenderable);
        if (_heldItemRenderable is { Enabled: true }) destination.Add(_heldItemRenderable);
    }

    private Material CreateUnlitMat(string name, Shader unlitShader, Texture2D mainTex, Color color)
    {
        var m = new Material(unlitShader) { Name = name };
        m.SetTexture("_MainTex", mainTex);
        m.SetColor("_MainColor", color);
        _ownedMaterials.Add(m);
        return m;
    }

    private Texture2D CreateSolidTex(byte r, byte g, byte b)
    {
        var tex = new Texture2D(1, 1, false, TextureImageFormat.Color4b);
        tex.SetData<byte>(new byte[] { r, g, b, 255 }.AsMemory());
        _ownedTextures.Add(tex);
        return tex;
    }

    private Material CreateEmissiveMat(string name, Shader shader, Texture2D mainTex, Color color, Texture2D? emitTex, float emitIntensity)
    {
        var m = new Material(shader) { Name = name };
        m.SetTexture("_MainTex", mainTex);
        m.SetColor("_MainColor", color);
        m.SetFloat("_Metallic", 0.0f);
        m.SetFloat("_Roughness", 0.85f);
        if (emitTex is not null && emitIntensity > 0f)
        {
            m.SetTexture("_EmissionTex", emitTex);
            m.SetFloat("_EmissionIntensity", emitIntensity);
        }
        _ownedMaterials.Add(m);
        return m;
    }

    private static Texture2D CreateTorchEmissionPaletteTexture()
    {
        // Only palette indices 6 & 7 (flame orange + golden core) emit blazing light; wood shaft stays richly shaded!
        byte[] rgba =
        [
             12,   8,   4, 255, // 0 wood (subtle warm bounce)
              6,   4,   2, 255, // 1 dark wood
              0,   0,   0, 255, // 2 diamond
              0,   0,   0, 255, // 3 diamond deep
              0,   0,   0, 255, // 4 iron
              0,   0,   0, 255, // 5 water
            255, 138,  20, 255, // 6 flame blazing orange
            255, 240, 128, 255, // 7 flame glowing white-gold core
        ];
        var tex = new Texture2D(8, 1, false, TextureImageFormat.Color4b);
        tex.Name = "DotsVoxelTorchEmitPalette";
        tex.SetData<byte>(rgba.AsMemory());
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        return tex;
    }

    // =========================================================================
    // Procedural Clean-Room Sky & Held Item Meshes
    // =========================================================================

    private static Texture2D CreateItemPaletteTexture()
    {
        // 8x1 crisp color palette texture sampled by UV.x = (index + 0.5) / 8f
        // 0: Oak Wood Handle   1: Dark Wood Outline   2: Bright Diamond Cyan   3: Deep Diamond Teal
        // 4: Forged Iron Gray  5: Vibrant Water Blue  6: Blazing Torch Flame   7: Bright Gold Core
        byte[] rgba =
        [
            152, 108,  60, 255, // 0 wood
             94,  62,  32, 255, // 1 dark wood
             74, 238, 240, 255, // 2 diamond cyan
             32, 178, 192, 255, // 3 diamond deep
            174, 180, 190, 255, // 4 iron silver
             42, 148, 236, 255, // 5 water blue
            255, 148,  28, 255, // 6 flame blazing orange
            255, 224,  76, 255, // 7 flame bright gold core
        ];
        var tex = new Texture2D(8, 1, false, TextureImageFormat.Color4b);
        tex.Name = "DotsVoxelItemPalette";
        tex.SetData<byte>(rgba.AsMemory());
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        return tex;
    }

    private static Mesh BuildStarfieldMesh(int starCount, float radius)
    {
        var verts = new List<Float3>(starCount * 4);
        var norms = new List<Float3>(starCount * 4);
        var uvs = new List<Float2>(starCount * 4);
        var idxs = new List<uint>(starCount * 6);

        for (int i = 0; i < starCount; i++)
        {
            uint h = SimdVoxelNoise.Hash32(i, 73, 199, 9871);
            float theta = (h & 0xFFFF) * (MathF.PI * 2f / 65535f);
            float u = ((h >> 16) & 0xFF) / 255f;
            float phi = MathF.Asin(0.14f + u * 0.84f); // upper sky hemisphere only
            Float3 dir = new(MathF.Cos(phi) * MathF.Cos(theta), MathF.Sin(phi), MathF.Cos(phi) * MathF.Sin(theta));
            Float3 pos = dir * radius;
            Float3 inward = -dir;
            Float3 refUp = MathF.Abs(inward.Y) > 0.95f ? Float3.UnitX : Float3.UnitY;
            Float3 right = Float3.Normalize(Float3.Cross(refUp, inward));
            Float3 up = Float3.Normalize(Float3.Cross(inward, right));

            float size = 1.6f + ((h >> 24) & 7) * 0.28f;
            uint b = (uint)verts.Count;
            verts.Add(pos - right * size - up * size);
            verts.Add(pos + right * size - up * size);
            verts.Add(pos + right * size + up * size);
            verts.Add(pos - right * size + up * size);
            for (int k = 0; k < 4; k++) norms.Add(inward);
            uvs.Add(new Float2(0, 0));
            uvs.Add(new Float2(1, 0));
            uvs.Add(new Float2(1, 1));
            uvs.Add(new Float2(0, 1));
            idxs.Add(b); idxs.Add(b + 1); idxs.Add(b + 2);
            idxs.Add(b); idxs.Add(b + 2); idxs.Add(b + 3);
        }

        return UploadMesh("DotsVoxelStarfield", verts, norms, uvs, idxs);
    }

    private static Mesh Build3DCloudLayerMesh()
    {
        // Classic Minecraft 3D volumetric blocky cloud blanket: 40x40 grid @ 16-block cells = 640x640m!
        const int grid = 40;
        const int half = grid / 2;
        const float cellSize = 16f;
        const float thickness = 3.6f;

        bool[,] occupied = new bool[grid, grid];
        for (int gz = 0; gz < grid; gz++)
        {
            for (int gx = 0; gx < grid; gx++)
            {
                // Periodic tileable cloud islands every 4 cells (= 64m) so snapping is 100% seamless!
                float fx = (gx & 7) * 0.785398f;
                float fz = (gz & 7) * 0.785398f;
                float wave = MathF.Sin(fx) * MathF.Cos(fz) + 0.55f * MathF.Sin(fx * 2f + 1.1f) * MathF.Sin(fz * 2f - 0.6f);
                occupied[gx, gz] = wave > 0.34f;
            }
        }

        var verts = new List<Float3>(4096);
        var norms = new List<Float3>(4096);
        var uvs = new List<Float2>(4096);
        var idxs = new List<uint>(6144);

        for (int gz = 0; gz < grid; gz++)
        {
            for (int gx = 0; gx < grid; gx++)
            {
                if (!occupied[gx, gz]) continue;
                float x0 = (gx - half) * cellSize;
                float z0 = (gz - half) * cellSize;
                float x1 = x0 + cellSize;
                float z1 = z0 + cellSize;
                float y0 = 0f;
                float y1 = thickness;

                // Top & bottom faces always visible
                AddQuad(verts, norms, uvs, idxs, new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), Float3.UnitY, 0.5f);
                AddQuad(verts, norms, uvs, idxs, new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), -Float3.UnitY, 0.5f);

                // Neighbor-culled vertical cloud walls for crisp blocky 3D volume
                if (gx + 1 >= grid || !occupied[gx + 1, gz])
                    AddQuad(verts, norms, uvs, idxs, new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), new(x1, y0, z1), Float3.UnitX, 0.5f);
                if (gx - 1 < 0 || !occupied[gx - 1, gz])
                    AddQuad(verts, norms, uvs, idxs, new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), new(x0, y0, z0), -Float3.UnitX, 0.5f);
                if (gz + 1 >= grid || !occupied[gx, gz + 1])
                    AddQuad(verts, norms, uvs, idxs, new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1), new(x0, y0, z1), Float3.UnitZ, 0.5f);
                if (gz - 1 < 0 || !occupied[gx, gz - 1])
                    AddQuad(verts, norms, uvs, idxs, new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), new(x1, y0, z0), -Float3.UnitZ, 0.5f);
            }
        }

        return UploadMesh("DotsVoxel3DClouds", verts, norms, uvs, idxs);
    }

    private static Mesh BuildDiamondPickaxeMesh()
    {
        var verts = new List<Float3>(512);
        var norms = new List<Float3>(512);
        var uvs = new List<Float2>(512);
        var idxs = new List<uint>(768);

        const float uWood = (0 + 0.5f) / 8f;
        const float uDarkWood = (1 + 0.5f) / 8f;
        const float uCyan = (2 + 0.5f) / 8f;
        const float uTeal = (3 + 0.5f) / 8f;
        const float px = 0.085f;
        const float thick = 0.09f;

        // Diagonal Oak handle from bottom-left to top-right
        for (int i = 0; i < 9; i++)
        {
            float cx = (i - 4) * px;
            float cy = (i - 4) * px;
            AddBox(verts, norms, uvs, idxs, cx - px * 0.55f, cy - px * 0.55f, -thick * 0.5f,
                cx + px * 0.55f, cy + px * 0.55f, thick * 0.5f, (i & 1) == 0 ? uWood : uDarkWood);
        }

        // Iconic curved Diamond Pickaxe head along upper-right arc
        (int gx, int gy, float u)[] head =
        [
            (1, 5, uTeal), (2, 5, uCyan), (3, 5, uCyan), (4, 5, uCyan), (5, 4, uCyan),
            (5, 3, uCyan), (5, 2, uCyan), (5, 1, uTeal),
            (4, 4, uCyan), (3, 4, uTeal), (4, 3, uTeal),
            (0, 4, uTeal), (4, 0, uTeal),
        ];
        foreach (var (gx, gy, colU) in head)
        {
            float cx = gx * px;
            float cy = gy * px;
            AddBox(verts, norms, uvs, idxs, cx - px * 0.58f, cy - px * 0.58f, -thick * 0.65f,
                cx + px * 0.58f, cy + px * 0.58f, thick * 0.65f, colU);
        }

        return UploadMesh("DotsVoxelHeldPickaxe", verts, norms, uvs, idxs);
    }

    private static Mesh BuildHeldTorchMesh()
    {
        var verts = new List<Float3>(256);
        var norms = new List<Float3>(256);
        var uvs = new List<Float2>(256);
        var idxs = new List<uint>(384);

        const float uWood = (0 + 0.5f) / 8f;
        const float uDarkWood = (1 + 0.5f) / 8f;
        const float uFlame = (6 + 0.5f) / 8f;
        const float uCore = (7 + 0.5f) / 8f;

        // Wooden shaft + charcoal collar + glowing layered flame tip
        AddBox(verts, norms, uvs, idxs, -0.09f, -0.58f, -0.09f, 0.09f, 0.24f, 0.09f, uWood);
        AddBox(verts, norms, uvs, idxs, -0.105f, 0.16f, -0.105f, 0.105f, 0.28f, 0.105f, uDarkWood);
        AddBox(verts, norms, uvs, idxs, -0.115f, 0.28f, -0.115f, 0.115f, 0.46f, 0.115f, uFlame);
        AddBox(verts, norms, uvs, idxs, -0.075f, 0.42f, -0.075f, 0.075f, 0.58f, 0.075f, uCore);

        return UploadMesh("DotsVoxelHeldTorch", verts, norms, uvs, idxs);
    }

    private static Mesh BuildWaterBucketMesh()
    {
        var verts = new List<Float3>(256);
        var norms = new List<Float3>(256);
        var uvs = new List<Float2>(256);
        var idxs = new List<uint>(384);

        const float uIron = (4 + 0.5f) / 8f;
        const float uWater = (5 + 0.5f) / 8f;

        // Tapered forged iron bucket + bright cerulean water pool at top
        AddBox(verts, norms, uvs, idxs, -0.30f, -0.42f, -0.30f, 0.30f, -0.26f, 0.30f, uIron);
        AddBox(verts, norms, uvs, idxs, -0.38f, -0.26f, -0.38f, 0.38f, 0.28f, 0.38f, uIron);
        AddBox(verts, norms, uvs, idxs, -0.44f, 0.24f, -0.44f, 0.44f, 0.34f, 0.44f, uIron);
        AddBox(verts, norms, uvs, idxs, -0.34f, 0.28f, -0.34f, 0.34f, 0.38f, 0.34f, uWater);

        return UploadMesh("DotsVoxelHeldWaterBucket", verts, norms, uvs, idxs);
    }

    private static Mesh BuildHeldLanternMesh()
    {
        var verts = new List<Float3>(256);
        var norms = new List<Float3>(256);
        var uvs = new List<Float2>(256);
        var idxs = new List<uint>(384);

        const float uIron = (4 + 0.5f) / 8f;
        const float uFlame = (6 + 0.5f) / 8f;
        const float uCore = (7 + 0.5f) / 8f;

        AddBox(verts, norms, uvs, idxs, -0.28f, -0.38f, -0.28f, 0.28f, -0.28f, 0.28f, uIron);
        AddBox(verts, norms, uvs, idxs, -0.24f, -0.28f, -0.24f, 0.24f, 0.24f, 0.24f, uFlame);
        AddBox(verts, norms, uvs, idxs, -0.14f, -0.18f, -0.14f, 0.14f, 0.16f, 0.14f, uCore);
        AddBox(verts, norms, uvs, idxs, -0.28f, 0.24f, -0.28f, 0.28f, 0.34f, 0.28f, uIron);
        AddBox(verts, norms, uvs, idxs, -0.10f, 0.34f, -0.10f, 0.10f, 0.48f, 0.10f, uIron);

        return UploadMesh("DotsVoxelHeldLantern", verts, norms, uvs, idxs);
    }

    private static Mesh BuildHeldBlockMesh()
    {
        var verts = new List<Float3>(64);
        var norms = new List<Float3>(64);
        var uvs = new List<Float2>(64);
        var idxs = new List<uint>(96);
        AddBox(verts, norms, uvs, idxs, -0.42f, -0.42f, -0.42f, 0.42f, 0.42f, 0.42f, (0 + 0.5f) / 8f);
        return UploadMesh("DotsVoxelHeldBlock", verts, norms, uvs, idxs);
    }

    private static Mesh BuildDiamondSwordMesh()
    {
        var verts = new List<Float3>(512);
        var norms = new List<Float3>(512);
        var uvs = new List<Float2>(512);
        var idxs = new List<uint>(768);

        const float uWood = (0 + 0.5f) / 8f;
        const float uDark = (1 + 0.5f) / 8f;
        const float uCyan = (2 + 0.5f) / 8f;
        const float uTeal = (3 + 0.5f) / 8f;
        const float px = 0.082f;
        const float thick = 0.085f;

        // Pommel & hilt grip
        AddBox(verts, norms, uvs, idxs, -4.5f * px, -4.5f * px, -thick * 0.6f, -3.3f * px, -3.3f * px, thick * 0.6f, uTeal);
        for (int i = -3; i <= -1; i++)
            AddBox(verts, norms, uvs, idxs, (i - 0.5f) * px, (i - 0.5f) * px, -thick * 0.5f, (i + 0.5f) * px, (i + 0.5f) * px, thick * 0.5f, (i & 1) == 0 ? uWood : uDark);

        // Crossguard
        for (int g = -2; g <= 2; g++)
            AddBox(verts, norms, uvs, idxs, (g - 0.55f) * px, (-g - 0.55f) * px, -thick * 0.7f, (g + 0.55f) * px, (-g + 0.55f) * px, thick * 0.7f, uTeal);

        // Faceted cyan diamond blade rising diagonally
        for (int b = 1; b <= 6; b++)
        {
            float w = b == 6 ? 0.65f : 0.95f;
            AddBox(verts, norms, uvs, idxs, (b - w) * px, (b - w) * px, -thick * 0.45f, (b + w) * px, (b + w) * px, thick * 0.45f, (b & 1) == 0 ? uCyan : uTeal);
        }
        return UploadMesh("DotsVoxelHeldDiamondSword", verts, norms, uvs, idxs);
    }

    private static Mesh BuildHeldBreadMesh()
    {
        var verts = new List<Float3>(128);
        var norms = new List<Float3>(128);
        var uvs = new List<Float2>(128);
        var idxs = new List<uint>(192);
        const float uCrust = (0 + 0.5f) / 8f;
        const float uDark = (1 + 0.5f) / 8f;
        AddBox(verts, norms, uvs, idxs, -0.36f, -0.18f, -0.22f, 0.36f, 0.16f, 0.22f, uCrust);
        AddBox(verts, norms, uvs, idxs, -0.28f, 0.14f, -0.18f, 0.28f, 0.22f, 0.18f, uDark);
        return UploadMesh("DotsVoxelHeldBread", verts, norms, uvs, idxs);
    }

    private static void AddBox(
        List<Float3> verts, List<Float3> norms, List<Float2> uvs, List<uint> idxs,
        float x0, float y0, float z0, float x1, float y1, float z1, float u)
    {
        AddQuad(verts, norms, uvs, idxs, new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), new(x1, y0, z1), Float3.UnitX, u);
        AddQuad(verts, norms, uvs, idxs, new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), new(x0, y0, z0), -Float3.UnitX, u);
        AddQuad(verts, norms, uvs, idxs, new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), Float3.UnitY, u);
        AddQuad(verts, norms, uvs, idxs, new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), -Float3.UnitY, u);
        AddQuad(verts, norms, uvs, idxs, new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1), new(x0, y0, z1), Float3.UnitZ, u);
        AddQuad(verts, norms, uvs, idxs, new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), new(x1, y0, z0), -Float3.UnitZ, u);
    }

    private static void AddQuad(
        List<Float3> verts, List<Float3> norms, List<Float2> uvs, List<uint> idxs,
        Float3 v0, Float3 v1, Float3 v2, Float3 v3, Float3 n, float u)
    {
        uint b = (uint)verts.Count;
        verts.Add(v0); verts.Add(v1); verts.Add(v2); verts.Add(v3);
        norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
        var uv = new Float2(u, 0.5f);
        uvs.Add(uv); uvs.Add(uv); uvs.Add(uv); uvs.Add(uv);
        idxs.Add(b); idxs.Add(b + 1); idxs.Add(b + 2);
        idxs.Add(b); idxs.Add(b + 2); idxs.Add(b + 3);
    }

    private static Mesh UploadMesh(string name, List<Float3> verts, List<Float3> norms, List<Float2> uvs, List<uint> idxs)
    {
        var m = new Mesh { Name = name, IndexFormat = IndexFormat.UInt32 };
        m.Vertices = verts.ToArray();
        m.Normals = norms.ToArray();
        m.UV = uvs.ToArray();
        m.Indices = idxs.ToArray();
        m.Upload();
        return m;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachFromRenderPipeline();
        bool deviceAlive = Graphics.BackendDevice != null && Graphics.BackendDevice.IsInitialized;
        for (int i = 0; i < _ownedMeshes.Count; i++)
        {
            if (deviceAlive) _ownedMeshes[i].Dispose();
            else GC.SuppressFinalize(_ownedMeshes[i]);
        }
        for (int i = 0; i < _ownedMaterials.Count; i++)
        {
            if (deviceAlive) _ownedMaterials[i].Dispose();
            else GC.SuppressFinalize(_ownedMaterials[i]);
        }
        for (int i = 0; i < _ownedTextures.Count; i++)
        {
            if (deviceAlive) _ownedTextures[i].Dispose();
            else GC.SuppressFinalize(_ownedTextures[i]);
        }
        if (deviceAlive)
        {
            _whiteTex?.Dispose();
            _paletteTex?.Dispose();
            _torchEmitPaletteTex?.Dispose();
        }
        else
        {
            if (_whiteTex is not null) GC.SuppressFinalize(_whiteTex);
            if (_paletteTex is not null) GC.SuppressFinalize(_paletteTex);
            if (_torchEmitPaletteTex is not null) GC.SuppressFinalize(_torchEmitPaletteTex);
        }
        _ownedMeshes.Clear();
        _ownedMaterials.Clear();
        _ownedTextures.Clear();
    }

    private sealed class SkyElementRenderable : IRenderable
    {
        private readonly PropertyState _props = new();
        private Mesh _mesh;
        private Material _material;
        private Float3 _pos;
        private Float4x4 _model = Float4x4.Identity;
        private AABB _bounds;
        public bool Enabled;

        public SkyElementRenderable(Mesh mesh, Material material)
        {
            _mesh = mesh;
            _material = material;
        }

        public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
        public bool ReceiveShadows => false;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;

        public void SetMeshAndMaterial(Mesh mesh, Material material)
        {
            _mesh = mesh;
            _material = material;
        }

        public void SetTransform(Float3 pos, Float4x4 model, float halfExtent)
        {
            _pos = pos;
            _model = model;
            Float3 ext = new(halfExtent, halfExtent, halfExtent);
            _bounds = new AABB(pos - ext, pos + ext);
        }

        public Material GetMaterial() => _material;
        public int GetLayer() => 0;
        public Float3 GetPosition() => _pos;

        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh,
            out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = _props;
            mesh = _mesh;
            model = _model;
            instanceData = null;
        }

        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = Enabled;
            bounds = _bounds;
        }
    }
}
