using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Classic Minecraft 3D targeted-block wireframe selection outline + 0..9 stage pixel-art mining break-crack overlay.
/// Renders via <see cref="RenderPipeline.OnCollectAdditionalRenderables"/> with 0 B/frame steady-state allocation.
/// </summary>
public sealed class VoxelBlockHighlightRenderer : IDisposable
{
    private Mesh? _outlineMesh;
    private Material? _outlineMat;
    private Texture2D? _darkTex;
    private HighlightRenderable? _outlineRenderable;

    // 10 progressive 16x16 alpha-clipped pixel-art break-crack stages (stage 0..9)
    private Mesh? _crackCubeMesh;
    private Material? _crackMat;
    private readonly Texture2D?[] _crackStageTextures = new Texture2D?[10];
    private HighlightRenderable? _crackRenderable;
    private int _activeCrackStage = -1;

    private bool _attached;
    private bool _disposed;

    public void InitializeGpuResources()
    {
        if (_outlineMesh is not null || _disposed) return;

        Shader unlit = Shader.LoadDefault(DefaultShader.Unlit);
        Shader std = Shader.LoadDefault(DefaultShader.Standard);

        _darkTex = new Texture2D(1, 1, false, TextureImageFormat.Color4b) { Name = "DotsVoxelOutlineTex" };
        _darkTex.SetData<byte>(new byte[] { 20, 22, 26, 255 }.AsMemory());

        _outlineMat = new Material(unlit) { Name = "DotsVoxelBlockOutlineMat" };
        _outlineMat.SetTexture("_MainTex", _darkTex);
        _outlineMat.SetColor("_MainColor", new Color(0.08f, 0.09f, 0.11f, 0.92f));

        _outlineMesh = BuildWireframeCubeMesh(size: 1.008f, barThickness: 0.016f);
        _outlineRenderable = new HighlightRenderable(_outlineMesh, _outlineMat);

        // Build all 10 progressive 16x16 MC break-crack textures (alpha-clipped dark stone fracture lines!)
        for (int stage = 0; stage < 10; stage++)
            _crackStageTextures[stage] = BuildCrackStageTexture(stage);

        _crackMat = new Material(std) { Name = "DotsVoxelBreakCrackMat" };
        _crackMat.SetTexture("_MainTex", _crackStageTextures[0]!);
        _crackMat.SetColor("_MainColor", new Color(0.10f, 0.10f, 0.12f, 1f));
        _crackMat.SetFloat("_AlphaClip", 1.0f);
        _crackMat.SetFloat("_AlphaCutoff", 0.45f);
        _crackMat.SetFloat("_Roughness", 0.95f);
        _crackMat.SetFloat("_Metallic", 0.0f);

        _crackCubeMesh = Mesh.CreateCube(new Float3(1.014f, 1.014f, 1.014f));
        _crackCubeMesh.Name = "DotsVoxelBreakCrackCube";
        _crackRenderable = new HighlightRenderable(_crackCubeMesh, _crackMat);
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

    public void SetTarget(bool visible, Int3 cell)
    {
        if (_outlineRenderable is null) return;
        _outlineRenderable.Enabled = visible;
        if (visible)
        {
            Float3 origin = new(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f);
            _outlineRenderable.SetTransform(origin, Float4x4.CreateTranslation(origin));
        }
    }

    public void SetBreakStage(bool active, Int3 cell, int stage0To9)
    {
        if (_crackRenderable is null || _crackMat is null) return;
        if (!active || stage0To9 < 0)
        {
            _crackRenderable.Enabled = false;
            return;
        }
        int clamped = Math.Clamp(stage0To9, 0, 9);
        if (clamped != _activeCrackStage)
        {
            _activeCrackStage = clamped;
            Texture2D? tex = _crackStageTextures[clamped];
            if (tex is not null) _crackMat.SetTexture("_MainTex", tex);
        }
        Float3 origin = new(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f);
        _crackRenderable.SetTransform(origin, Float4x4.CreateTranslation(origin));
        _crackRenderable.Enabled = true;
    }

    /// <summary>Generates a crisp 16x16 alpha-cutout spiderweb fracture overlay growing from stage 0 to stage 9.</summary>
    private static Texture2D BuildCrackStageTexture(int stage)
    {
        const int sz = 16;
        byte[] rgba = new byte[sz * sz * 4];
        bool[,] mask = new bool[sz, sz];

        // 8 branching fracture rays radiating outward from block center as stage grows 0 -> 9!
        (float dx, float dy)[] rays =
        [
            ( 1.0f,  0.3f), (-1.0f,  0.4f), ( 0.35f,  1.0f), (-0.4f, -1.0f),
            ( 0.85f, -0.75f), (-0.85f, -0.70f), ( 0.75f,  0.80f), (-0.75f,  0.80f),
        ];

        int rayCount = Math.Clamp(2 + stage, 2, rays.Length);
        float maxLen = 1.8f + stage * 0.82f;

        void Plot(int x, int y)
        {
            if ((uint)x < sz && (uint)y < sz) mask[x, y] = true;
        }

        Plot(7, 7); Plot(8, 8);
        if (stage >= 2) { Plot(7, 8); Plot(8, 7); }

        for (int r = 0; r < rayCount; r++)
        {
            float cx = 7.5f, cy = 7.5f;
            float dx = rays[r].dx, dy = rays[r].dy;
            int steps = (int)MathF.Ceiling(maxLen * 1.4f);
            for (int s = 1; s <= steps; s++)
            {
                float frac = s / (float)steps;
                float jag = MathF.Sin(s * 2.1f + r * 1.7f) * 0.45f;
                int px = (int)MathF.Round(cx + dx * (frac * maxLen) - dy * jag);
                int py = (int)MathF.Round(cy + dy * (frac * maxLen) + dx * jag);
                Plot(px, py);
                if (stage >= 5 && (s & 1) == 0) Plot(px + 1, py);
                if (stage >= 7 && s > 2) Plot(px, py + ((r & 1) == 0 ? 1 : -1));
            }
        }

        // Extra shattered rim cracks at stages 7..9
        if (stage >= 7)
        {
            for (int i = 0; i < sz; i++)
            {
                if (((i * 7 + stage * 3) & 3) == 0)
                {
                    Plot(i, 1); Plot(i, 14); Plot(1, i); Plot(14, i);
                }
            }
        }

        for (int y = 0; y < sz; y++)
        {
            for (int x = 0; x < sz; x++)
            {
                int o = (y * sz + x) * 4;
                if (mask[x, y])
                {
                    byte shade = (byte)(18 + (((x * 13 + y * 7) & 3) * 8));
                    rgba[o + 0] = shade;
                    rgba[o + 1] = shade;
                    rgba[o + 2] = (byte)(shade + 4);
                    rgba[o + 3] = 255;
                }
                else
                {
                    rgba[o + 3] = 0;
                }
            }
        }

        var tex = new Texture2D(sz, sz, false, TextureImageFormat.Color4b) { Name = $"DotsVoxelCrack_{stage}" };
        tex.SetData<byte>(rgba.AsMemory());
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        tex.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
        return tex;
    }

    private static Mesh BuildWireframeCubeMesh(float size, float barThickness)
    {
        var v = new List<Float3>(288);
        var n = new List<Float3>(288);
        var uv = new List<Float2>(288);
        var idx = new List<uint>(432);

        float h = size * 0.5f;
        float t = barThickness * 0.5f;

        void Box(float x0, float y0, float z0, float x1, float y1, float z1)
        {
            void Q(Float3 a, Float3 b, Float3 c, Float3 d, Float3 nrm)
            {
                uint s = (uint)v.Count;
                v.Add(a); v.Add(b); v.Add(c); v.Add(d);
                n.Add(nrm); n.Add(nrm); n.Add(nrm); n.Add(nrm);
                uv.Add(Float2.Zero); uv.Add(Float2.Zero); uv.Add(Float2.Zero); uv.Add(Float2.Zero);
                idx.Add(s); idx.Add(s + 1); idx.Add(s + 2);
                idx.Add(s); idx.Add(s + 2); idx.Add(s + 3);
            }
            Q(new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), new(x1, y0, z1), Float3.UnitX);
            Q(new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), new(x0, y0, z0), -Float3.UnitX);
            Q(new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), Float3.UnitY);
            Q(new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), -Float3.UnitY);
            Q(new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1), new(x0, y0, z1), Float3.UnitZ);
            Q(new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), new(x1, y0, z0), -Float3.UnitZ);
        }

        foreach (float sx in new[] { -h, h })
            foreach (float sz in new[] { -h, h })
                Box(sx - t, -h - t, sz - t, sx + t, h + t, sz + t);
        foreach (float sy in new[] { -h, h })
            foreach (float sz in new[] { -h, h })
                Box(-h - t, sy - t, sz - t, h + t, sy + t, sz + t);
        foreach (float sx in new[] { -h, h })
            foreach (float sy in new[] { -h, h })
                Box(sx - t, sy - t, -h - t, sx + t, sy + t, h + t);

        var m = new Mesh { Name = "DotsVoxelBlockOutline", IndexFormat = IndexFormat.UInt32 };
        m.Vertices = v.ToArray();
        m.Normals = n.ToArray();
        m.UV = uv.ToArray();
        m.Indices = idx.ToArray();
        m.Upload();
        return m;
    }

    private void CollectIntoPipeline(Scene scene, Camera camera, List<IRenderable> destination)
    {
        if (_outlineRenderable is { Enabled: true }) destination.Add(_outlineRenderable);
        if (_crackRenderable is { Enabled: true }) destination.Add(_crackRenderable);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachFromRenderPipeline();
        bool alive = Graphics.BackendDevice != null && Graphics.BackendDevice.IsInitialized;
        if (alive)
        {
            _outlineMesh?.Dispose(); _outlineMat?.Dispose(); _darkTex?.Dispose();
            _crackCubeMesh?.Dispose(); _crackMat?.Dispose();
            for (int i = 0; i < _crackStageTextures.Length; i++) _crackStageTextures[i]?.Dispose();
        }
        else
        {
            if (_outlineMesh is not null) GC.SuppressFinalize(_outlineMesh);
            if (_outlineMat is not null) GC.SuppressFinalize(_outlineMat);
            if (_darkTex is not null) GC.SuppressFinalize(_darkTex);
            if (_crackCubeMesh is not null) GC.SuppressFinalize(_crackCubeMesh);
            if (_crackMat is not null) GC.SuppressFinalize(_crackMat);
            for (int i = 0; i < _crackStageTextures.Length; i++)
                if (_crackStageTextures[i] is not null) GC.SuppressFinalize(_crackStageTextures[i]!);
        }
    }

    private sealed class HighlightRenderable : IRenderable
    {
        private readonly PropertyState _props = new();
        private readonly Mesh _mesh;
        private readonly Material _mat;
        private Float3 _pos;
        private Float4x4 _model = Float4x4.Identity;
        private AABB _bounds;
        public bool Enabled;

        public HighlightRenderable(Mesh mesh, Material mat) { _mesh = mesh; _mat = mat; }
        public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
        public bool ReceiveShadows => false;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;

        public void SetTransform(Float3 pos, Float4x4 model)
        {
            _pos = pos;
            _model = model;
            _bounds = new AABB(pos - Float3.One, pos + Float3.One);
        }
        public Material GetMaterial() => _mat;
        public int GetLayer() => 0;
        public Float3 GetPosition() => _pos;
        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = _props; mesh = _mesh; model = _model; instanceData = null;
        }
        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = Enabled; bounds = _bounds;
        }
    }
}
