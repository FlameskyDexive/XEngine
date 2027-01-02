using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Zero-GameObject, 0 B/frame steady-state articulated voxel character riding a swept Hang-Glider
/// attached to <see cref="RenderPipeline.OnCollectAdditionalRenderables"/>:
/// - Swept crimson-and-gold delta glider canopy + oak timber spars + control trapeze bar
/// - Twin warm glowing wingtip iron lanterns + animated trailing wind-stream ribbons
/// - Multi-part voxel explorer pilot (goggled head, cyan tunic, harness, arms gripping bar, animated legs &amp; fluttering cape)
/// Works identically across Vulkan and OpenGL backends.
/// </summary>
public sealed class VoxelGliderCharacterRenderer : IDisposable
{
    private readonly List<Mesh> _ownedMeshes = new(6);
    private readonly List<Material> _ownedMaterials = new(4);
    private readonly List<Texture2D> _ownedTextures = new(4);

    private GliderPartRenderable? _gliderAndPilot;
    private GliderPartRenderable? _leftLeg;
    private GliderPartRenderable? _rightLeg;
    private GliderPartRenderable? _cape;
    private GliderPartRenderable? _windTrails;

    private bool _initialized;
    private bool _attached;
    private bool _disposed;
    private float _animTime;

    public bool Visible { get; set; }

    public void InitializeGpuResources()
    {
        if (_initialized || _disposed) return;
        _initialized = true;

        Shader std = Shader.LoadDefault(DefaultShader.Standard);
        Shader unlit = Shader.LoadDefault(DefaultShader.Unlit);

        Texture2D palette = CreateGliderPaletteTexture();
        Texture2D emitPalette = CreateGliderEmissionPaletteTexture();
        _ownedTextures.Add(palette);
        _ownedTextures.Add(emitPalette);

        var mainMat = new Material(std) { Name = "DotsVoxelGliderMat" };
        mainMat.SetTexture("_MainTex", palette);
        mainMat.SetColor("_MainColor", new Color(1f, 1f, 1f, 1f));
        mainMat.SetFloat("_Metallic", 0.05f);
        mainMat.SetFloat("_Roughness", 0.72f);
        mainMat.SetTexture("_EmissionTex", emitPalette);
        mainMat.SetFloat("_EmissionIntensity", 2.4f);
        _ownedMaterials.Add(mainMat);

        Texture2D ribbonTex = new(1, 1, false, TextureImageFormat.Color4b);
        ribbonTex.SetData<byte>(new byte[] { 255, 248, 224, 255 }.AsMemory());
        _ownedTextures.Add(ribbonTex);

        var trailMat = new Material(unlit) { Name = "DotsVoxelGliderTrailMat" };
        trailMat.SetTexture("_MainTex", ribbonTex);
        trailMat.SetColor("_MainColor", new Color(0.86f, 0.96f, 1.00f, 0.65f));
        _ownedMaterials.Add(trailMat);

        Mesh gliderMesh = BuildGliderAndUpperPilotMesh();
        Mesh legMesh = BuildPilotLegMesh();
        Mesh capeMesh = BuildPilotCapeMesh();
        Mesh trailMesh = BuildWingtipTrailMesh();

        _ownedMeshes.Add(gliderMesh);
        _ownedMeshes.Add(legMesh);
        _ownedMeshes.Add(capeMesh);
        _ownedMeshes.Add(trailMesh);

        _gliderAndPilot = new GliderPartRenderable(gliderMesh, mainMat);
        _leftLeg = new GliderPartRenderable(legMesh, mainMat);
        _rightLeg = new GliderPartRenderable(legMesh, mainMat);
        _cape = new GliderPartRenderable(capeMesh, mainMat);
        _windTrails = new GliderPartRenderable(trailMesh, trailMat);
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

    /// <summary>Updates world-space pose of glider, pilot limbs, fluttering cape, and wingtip wind trails (0 B alloc).</summary>
    public void UpdatePose(Float3 position, float yawRad, float pitchRad, float rollRad, float airspeed, float dt)
    {
        if (!_initialized || _disposed || _gliderAndPilot is null) return;

        _animTime += dt;
        bool show = Visible;
        _gliderAndPilot.Enabled = show;
        _leftLeg!.Enabled = show;
        _rightLeg!.Enabled = show;
        _cape!.Enabled = show;
        _windTrails!.Enabled = show && airspeed > 12f;
        if (!show) return;

        // Build orthonormal flight basis: +Z forward, +Y up, +X right
        Float3 fwd = Float3.Normalize(new Float3(
            MathF.Sin(yawRad) * MathF.Cos(pitchRad),
            MathF.Sin(pitchRad),
            MathF.Cos(yawRad) * MathF.Cos(pitchRad)));
        Float3 worldUp = Float3.UnitY;
        Float3 right = Float3.Cross(worldUp, fwd);
        float rLen = Float3.Length(right);
        right = rLen > 1e-4f ? right / rLen : Float3.UnitX;
        Float3 up = Float3.Cross(fwd, right);

        // Apply banking roll around forward axis
        float cr = MathF.Cos(rollRad);
        float sr = MathF.Sin(rollRad);
        Float3 bankedRight = right * cr + up * sr;
        Float3 bankedUp = -right * sr + up * cr;

        // Silky-smooth aerodynamic pose (zero high-frequency vertical hover jitter!)
        Float3 rootPos = position;

        Float4x4 rootMat = MakeBasisMatrix(bankedRight, bankedUp, fwd, rootPos);
        _gliderAndPilot.SetTransform(rootPos, rootMat, 6.0f);

        // Articulated trailing legs kicking gently in the slipstream
        float speedFactor = Math.Clamp(airspeed / 45f, 0.3f, 1.5f);
        float kickL = MathF.Sin(_animTime * 6.5f * speedFactor) * 0.16f - 0.18f;
        float kickR = MathF.Sin(_animTime * 6.5f * speedFactor + MathF.PI) * 0.16f - 0.18f;

        UpdateHingedPart(_leftLeg, rootPos, bankedRight, bankedUp, fwd, new Float3(-0.18f, -0.78f, -0.52f), kickL);
        UpdateHingedPart(_rightLeg, rootPos, bankedRight, bankedUp, fwd, new Float3(0.18f, -0.78f, -0.52f), kickR);

        // Fluttering explorer cape streaming behind pilot shoulders
        float capeFlap = MathF.Sin(_animTime * 14.0f * speedFactor) * 0.14f + 0.08f;
        UpdateHingedPart(_cape, rootPos, bankedRight, bankedUp, fwd, new Float3(0f, -0.46f, -0.18f), capeFlap);

        // Wingtip slipstream ribbons scale smoothly with airspeed
        float trailStretch = Math.Clamp((airspeed - 10f) / 36f, 0.35f, 1.45f);
        Float4x4 trailMat = new(
            new Float4(bankedRight, 0f),
            new Float4(bankedUp, 0f),
            new Float4(fwd * trailStretch, 0f),
            new Float4(rootPos, 1f));
        _windTrails.SetTransform(rootPos, trailMat, 9.0f);
    }

    private static void UpdateHingedPart(
        GliderPartRenderable part,
        Float3 rootPos,
        Float3 r, Float3 u, Float3 f,
        Float3 localPivot,
        float pitchOffsetRad)
    {
        Float3 pivotWorld = rootPos + r * localPivot.X + u * localPivot.Y + f * localPivot.Z;
        float c = MathF.Cos(pitchOffsetRad);
        float s = MathF.Sin(pitchOffsetRad);
        Float3 pu = u * c - f * s;
        Float3 pf = u * s + f * c;
        part.SetTransform(pivotWorld, MakeBasisMatrix(r, pu, pf, pivotWorld), 3.0f);
    }

    private static Float4x4 MakeBasisMatrix(Float3 r, Float3 u, Float3 f, Float3 pos) => new(
        new Float4(r, 0f),
        new Float4(u, 0f),
        new Float4(f, 0f),
        new Float4(pos, 1f));

    private void CollectIntoPipeline(Scene scene, Camera camera, List<IRenderable> destination)
    {
        if (_gliderAndPilot is { Enabled: true }) destination.Add(_gliderAndPilot);
        if (_leftLeg is { Enabled: true }) destination.Add(_leftLeg);
        if (_rightLeg is { Enabled: true }) destination.Add(_rightLeg);
        if (_cape is { Enabled: true }) destination.Add(_cape);
        if (_windTrails is { Enabled: true }) destination.Add(_windTrails);
    }

    // =========================================================================
    // 16-Color Clean-Room Voxel Palette & Procedural Articulated Glider Meshes
    // =========================================================================

    private const int PalCount = 16;

    private static Texture2D CreateGliderPaletteTexture()
    {
        // 0: Crimson Sail    1: Deep Crimson Rib   2: Gold Wing Trim   3: Warm Oak Wood
        // 4: Dark Timber     5: Explorer Skin      6: Dark Hair        7: Aviator Goggles Cyan
        // 8: Tunic Cyan      9: Harness Leather   10: Indigo Pants    11: Dark Boots
        // 12: Cape Crimson  13: Iron Lantern      14: Blazing Lantern 15: White Gold Core
        byte[] rgba =
        [
            214,  48,  44, 255, // 0 crimson sail
            156,  28,  32, 255, // 1 deep crimson rib
            246, 198,  66, 255, // 2 gold wing trim
            154, 108,  60, 255, // 3 warm oak wood
             86,  56,  30, 255, // 4 dark timber
            234, 188, 146, 255, // 5 skin
             56,  40,  28, 255, // 6 hair
             78, 224, 246, 255, // 7 aviator goggles cyan
             42, 168, 206, 255, // 8 cyan explorer tunic
            116,  72,  42, 255, // 9 harness leather
             46,  64, 128, 255, // 10 pants
             42,  38,  44, 255, // 11 boots
            188,  42,  52, 255, // 12 cape
             68,  72,  82, 255, // 13 iron frame
            255, 174,  44, 255, // 14 blazing lantern amber
            255, 244, 168, 255, // 15 lantern white-gold core
        ];
        var tex = new Texture2D(PalCount, 1, false, TextureImageFormat.Color4b);
        tex.Name = "DotsVoxelGliderPalette";
        tex.SetData<byte>(rgba.AsMemory());
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        return tex;
    }

    private static Texture2D CreateGliderEmissionPaletteTexture()
    {
        byte[] rgba = new byte[PalCount * 4];
        // Subtle ambient readability lift on sail & gold trim + blazing emission on wingtip lanterns & goggles!
        SetPal(rgba, 0, 42, 10, 10);
        SetPal(rgba, 2, 58, 44, 12);
        SetPal(rgba, 7, 45, 160, 195);
        SetPal(rgba, 8, 12, 34, 46);
        SetPal(rgba, 12, 36, 10, 12);
        SetPal(rgba, 14, 255, 152, 32);
        SetPal(rgba, 15, 255, 244, 168);
        var tex = new Texture2D(PalCount, 1, false, TextureImageFormat.Color4b);
        tex.Name = "DotsVoxelGliderEmitPalette";
        tex.SetData<byte>(rgba.AsMemory());
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        return tex;
    }

    private static void SetPal(byte[] arr, int idx, byte r, byte g, byte b)
    {
        int o = idx * 4;
        arr[o] = r; arr[o + 1] = g; arr[o + 2] = b; arr[o + 3] = 255;
    }

    private static Mesh BuildGliderAndUpperPilotMesh()
    {
        var b = new VoxelBoxBuilder("DotsVoxelGliderAndPilot");

        // --- 1. Swept Delta Hang-Glider Canopy (5.2 blocks wingspan, dihedral lift!) ---
        // Center nose & keel beam
        b.AddBox(-0.18f, 0.34f, -1.25f, 0.18f, 0.50f, 1.65f, 4); // dark keel
        b.AddBox(-0.28f, 0.42f, 0.95f, 0.28f, 0.54f, 1.55f, 2);  // golden nose cap
        // Twin swept wing panels built from stepped voxel segments (unmistakable crisp MC look!)
        for (int s = 0; s < 6; s++)
        {
            float x0 = 0.16f + s * 0.41f;
            float x1 = x0 + 0.43f;
            float y = 0.46f + s * 0.055f; // sleek dihedral upward wing angle!
            float zFront = 1.25f - s * 0.34f;
            float zBack = -0.58f - s * 0.17f;

            // Main crimson sail panel (both +X and -X wings)
            int sailPal = (s & 1) == 0 ? 0 : 1;
            b.AddBox(x0, y, zBack, x1, y + 0.09f, zFront, sailPal);
            b.AddBox(-x1, y, zBack, -x0, y + 0.09f, zFront, sailPal);

            // Golden leading-edge aerodynamic trim & dark oak wing spar underneath
            b.AddBox(x0, y + 0.01f, zFront - 0.18f, x1, y + 0.12f, zFront + 0.06f, 2);
            b.AddBox(-x1, y + 0.01f, zFront - 0.18f, -x0, y + 0.12f, zFront + 0.06f, 2);
            b.AddBox(x0, y - 0.07f, zFront - 0.32f, x1, y, zFront - 0.16f, 3);
            b.AddBox(-x1, y - 0.07f, zFront - 0.32f, -x0, y, zFront - 0.16f, 3);
        }

        // Tail horizontal stabilizer & gold-tipped rudder fin
        b.AddBox(-0.62f, 0.40f, -1.55f, 0.62f, 0.48f, -1.12f, 0);
        b.AddBox(-0.62f, 0.40f, -1.58f, 0.62f, 0.49f, -1.46f, 2);
        b.AddBox(-0.05f, 0.44f, -1.56f, 0.05f, 0.94f, -1.14f, 1);
        b.AddBox(-0.06f, 0.84f, -1.58f, 0.06f, 0.98f, -1.24f, 2);

        // Twin Glowing Iron Wingtip Navigation Lanterns + Nose Beacon Lantern!
        foreach (float side in new[] { -2.62f, 2.62f })
        {
            b.AddBox(side - 0.11f, 0.56f, -1.52f, side + 0.11f, 0.64f, -1.30f, 13);
            b.AddBox(side - 0.10f, 0.36f, -1.51f, side + 0.10f, 0.56f, -1.31f, 14);
            b.AddBox(side - 0.06f, 0.40f, -1.47f, side + 0.06f, 0.52f, -1.35f, 15);
            b.AddBox(side - 0.11f, 0.30f, -1.52f, side + 0.11f, 0.36f, -1.30f, 13);
        }
        // Under-nose warm headlight lantern
        b.AddBox(-0.11f, 0.16f, 1.24f, 0.11f, 0.36f, 1.46f, 14);
        b.AddBox(-0.07f, 0.20f, 1.28f, 0.07f, 0.32f, 1.42f, 15);

        // Control A-Frame Trapeze Bar & Harness Straps
        b.AddBox(-0.68f, -0.32f, 0.32f, 0.68f, -0.22f, 0.42f, 3); // horizontal grip bar
        b.AddBox(-0.66f, -0.24f, 0.34f, -0.56f, 0.44f, 0.44f, 4); // left strut
        b.AddBox(0.56f, -0.24f, 0.34f, 0.66f, 0.44f, 0.44f, 4);   // right strut
        b.AddBox(-0.06f, -0.52f, -0.06f, 0.06f, 0.36f, 0.06f, 9); // main harness tether

        // --- 2. Articulated Voxel Explorer Pilot (prone aerodynamic posture gripping bar!) ---
        // Head (facing forward +Z, slightly tilted up to watch the horizon)
        b.AddBox(-0.24f, -0.66f, 0.22f, 0.24f, -0.18f, 0.70f, 5);  // face/head
        b.AddBox(-0.25f, -0.34f, 0.20f, 0.25f, -0.16f, 0.72f, 6);  // hair cap
        b.AddBox(-0.26f, -0.50f, 0.64f, 0.26f, -0.34f, 0.74f, 7);  // glowing cyan aviator goggles!

        // Explorer Torso (pitched horizontally beneath glider keel)
        b.AddBox(-0.28f, -0.84f, -0.52f, 0.28f, -0.46f, 0.24f, 8); // cyan tunic
        b.AddBox(-0.30f, -0.86f, -0.26f, 0.30f, -0.44f, -0.08f, 9); // leather flight harness belt

        // Left & Right Arms reaching forward/up to grip the trapeze control bar!
        b.AddBox(-0.48f, -0.58f, 0.06f, -0.28f, -0.32f, 0.44f, 8);
        b.AddBox(-0.52f, -0.36f, 0.28f, -0.34f, -0.18f, 0.46f, 5); // left hand on bar
        b.AddBox(0.28f, -0.58f, 0.06f, 0.48f, -0.32f, 0.44f, 8);
        b.AddBox(0.34f, -0.36f, 0.28f, 0.52f, -0.18f, 0.46f, 5);   // right hand on bar

        return b.Build();
    }

    private static Mesh BuildPilotLegMesh()
    {
        var b = new VoxelBoxBuilder("DotsVoxelPilotLeg");
        // Extends backward (-Z) from hip pivot
        b.AddBox(-0.11f, -0.12f, -0.56f, 0.11f, 0.12f, 0.02f, 10); // indigo pants
        b.AddBox(-0.12f, -0.13f, -0.82f, 0.12f, 0.13f, -0.54f, 11); // dark explorer boot
        return b.Build();
    }

    private static Mesh BuildPilotCapeMesh()
    {
        var b = new VoxelBoxBuilder("DotsVoxelPilotCape");
        // Crimson gold-bordered adventure cape trailing backward from shoulders
        b.AddBox(-0.26f, -0.03f, -1.06f, 0.26f, 0.04f, 0.02f, 12);
        b.AddBox(-0.27f, -0.04f, -1.12f, 0.27f, 0.05f, -0.96f, 2); // gold cape hem
        return b.Build();
    }

    private static Mesh BuildWingtipTrailMesh()
    {
        var b = new VoxelBoxBuilder("DotsVoxelGliderTrails");
        // Sleek tapered aerodynamic wind wisps trailing gently behind both wingtip lanterns
        foreach (float side in new[] { -2.62f, 2.62f })
        {
            b.AddBox(side - 0.024f, 0.45f, -2.65f, side + 0.024f, 0.485f, -1.58f, 15);
            b.AddBox(side - 0.014f, 0.458f, -3.55f, side + 0.014f, 0.478f, -2.65f, 15);
        }
        return b.Build();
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
        _ownedMeshes.Clear();
        _ownedMaterials.Clear();
        _ownedTextures.Clear();
    }

    private sealed class VoxelBoxBuilder
    {
        private readonly string _name;
        private readonly List<Float3> _v = new(256);
        private readonly List<Float3> _n = new(256);
        private readonly List<Float2> _uv = new(256);
        private readonly List<uint> _idx = new(384);

        public VoxelBoxBuilder(string name) => _name = name;

        public void AddBox(float x0, float y0, float z0, float x1, float y1, float z1, int palIndex)
        {
            float u = (palIndex + 0.5f) / PalCount;
            var uv = new Float2(u, 0.5f);
            // Match exact outward winding verified in VoxelSkyAndHeldItemRenderer (Standard/Unlit Cull Back)
            AddQuad(new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), new(x1, y0, z1), new(1, 0, 0), uv);
            AddQuad(new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), new(x0, y0, z0), new(-1, 0, 0), uv);
            AddQuad(new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), new(0, 1, 0), uv);
            AddQuad(new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), new(0, -1, 0), uv);
            AddQuad(new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1), new(x0, y0, z1), new(0, 0, 1), uv);
            AddQuad(new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), new(x1, y0, z0), new(0, 0, -1), uv);
        }

        private void AddQuad(Float3 p0, Float3 p1, Float3 p2, Float3 p3, Float3 n, Float2 uv)
        {
            uint b = (uint)_v.Count;
            _v.Add(p0); _v.Add(p1); _v.Add(p2); _v.Add(p3);
            _n.Add(n); _n.Add(n); _n.Add(n); _n.Add(n);
            _uv.Add(uv); _uv.Add(uv); _uv.Add(uv); _uv.Add(uv);
            _idx.Add(b + 0); _idx.Add(b + 1); _idx.Add(b + 2);
            _idx.Add(b + 0); _idx.Add(b + 2); _idx.Add(b + 3);
        }

        public Mesh Build()
        {
            var m = new Mesh { Name = _name, IndexFormat = IndexFormat.UInt32 };
            m.Vertices = _v.ToArray();
            m.Normals = _n.ToArray();
            m.UV = _uv.ToArray();
            m.Indices = _idx.ToArray();
            m.Upload();
            return m;
        }
    }

    private sealed class GliderPartRenderable : IRenderable
    {
        private readonly PropertyState _properties = new();
        private readonly Mesh _mesh;
        private readonly Material _material;
        private Float3 _position;
        private Float4x4 _model = Float4x4.Identity;
        private AABB _bounds;

        public bool Enabled { get; set; }
        public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
        public bool ReceiveShadows => false;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;

        public GliderPartRenderable(Mesh mesh, Material material)
        {
            _mesh = mesh;
            _material = material;
        }

        public void SetTransform(Float3 pos, Float4x4 model, float halfExtent)
        {
            _position = pos;
            _model = model;
            _bounds = new AABB(pos - new Float3(halfExtent), pos + new Float3(halfExtent));
        }

        public Material GetMaterial() => _material;
        public int GetLayer() => 0;
        public Float3 GetPosition() => _position;

        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh,
            out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = _properties;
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
