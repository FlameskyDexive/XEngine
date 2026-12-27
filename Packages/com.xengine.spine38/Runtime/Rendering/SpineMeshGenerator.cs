using System;
using System.Collections.Generic;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>Mesh generation options matching spine-unity 3.8 <c>MeshGenerator.Settings</c>.</summary>
public struct SpineMeshGeneratorSettings
{
    public bool PmaVertexColors;
    public bool TintBlack;
    public bool AddNormals;
    public float ZSpacing;

    public static SpineMeshGeneratorSettings Default => new()
    {
        PmaVertexColors = true,
        TintBlack = false,
        AddNormals = false,
        ZSpacing = 0f,
    };
}

/// <summary>CPU mesh for one texture / blend-mode / custom-material run of a skeleton draw order.</summary>
public struct SpineMeshBatch
{
    public Texture2D? Texture;
    public BlendMode BlendMode;
    public Material? CustomMaterial;
    public Float3[] Vertices;
    public Float2[] UVs;
    public Float2[]? UV2s;
    public Float2[]? UV3s;
    public Float3[]? Normals;
    public Color32[] Colors;
    public uint[] Indices;
}

/// <summary>
/// Builds triangle meshes from a posed 3.8 <see cref="Skeleton"/>. Follows spine-unity 3.8
/// MeshGenerator vertex/UV/TintBlack/Normals/ZSpacing pairing with zero steady-state allocations.
/// </summary>
public sealed class SpineMeshGenerator
{
    private static readonly int[] QuadTriangles = [0, 1, 2, 2, 3, 0];

    private readonly SkeletonClipping _clipper = new();
    private float[] _world = new float[8];
    private SpineMeshBatch[] _batches = new SpineMeshBatch[4];
    private int _batchCount;
    private Float3[] _verts = [];
    private Float2[] _uvOut = [];
    private Float2[] _uv2Out = [];
    private Float2[] _uv3Out = [];
    private Float3[] _normalsOut = [];
    private Color32[] _colors = [];
    private uint[] _indices = [];
    private int _vertexCount;
    private int _indexCount;
    private Texture2D? _currentTexture;
    private BlendMode _currentBlend;
    private Material? _currentCustomMaterial;
    private bool _batchOpen;
    private SpineMeshGeneratorSettings _activeSettings;
    private Float3 _boundsMin;
    private Float3 _boundsMax;
    private bool _hasBounds;

    private bool _waitingForPage;
    public int BatchCount => _batchCount;
    public bool HasBounds => _hasBounds;
    public Float3 BoundsMin => _boundsMin;
    public Float3 BoundsMax => _boundsMax;

    public SpineMeshBatch GetBatch(int index) => _batches[index];

    public void Build(Skeleton skeleton, Color tint)
        => Build(skeleton, tint, SpineMeshGeneratorSettings.Default, customSlotMaterials: null);

    public void Build(
        Skeleton skeleton,
        Color tint,
        in SpineMeshGeneratorSettings settings,
        Dictionary<Slot, Material>? customSlotMaterials = null)
    {
        _activeSettings = settings;
        _batchCount = 0;
        _waitingForPage = false;
        _vertexCount = 0;
        _indexCount = 0;
        _batchOpen = false;
        _hasBounds = false;
        _boundsMin = new Float3(float.MaxValue, float.MaxValue, float.MaxValue);
        _boundsMax = new Float3(float.MinValue, float.MinValue, float.MinValue);
        _clipper.ClipEnd();

        bool hasSlotOverrides = customSlotMaterials != null && customSlotMaterials.Count > 0;
        bool flippedWinding = (skeleton.ScaleX * skeleton.ScaleY) < 0f;
        Float3 normal = flippedWinding ? new Float3(0f, 0f, 1f) : new Float3(0f, 0f, -1f);

        ExposedList<Slot> drawOrder = skeleton.DrawOrder;
        Slot[] slots = drawOrder.Items;
        int slotCount = drawOrder.Count;
        int visibleSlotIndex = 0;

        for (int i = 0; i < slotCount; i++)
        {
            Slot slot = slots[i];
            if (!slot.Bone.Active)
            {
                _clipper.ClipEnd(slot);
                continue;
            }

            Attachment? attachment = slot.Attachment;
            if (attachment is ClippingAttachment clip)
            {
                _clipper.ClipStart(slot, clip);
                continue;
            }

            Material? slotMat = null;
            if (hasSlotOverrides)
                customSlotMaterials!.TryGetValue(slot, out slotMat);

            float z = visibleSlotIndex * settings.ZSpacing;

            if (attachment is RegionAttachment region)
            {
                AppendRegion(skeleton, slot, region, tint, z, normal, slotMat);
                visibleSlotIndex++;
            }
            else if (attachment is MeshAttachment mesh)
            {
                AppendMesh(skeleton, slot, mesh, tint, z, normal, slotMat);
                visibleSlotIndex++;
            }

            _clipper.ClipEnd(slot);
        }

        _clipper.ClipEnd();
        Flush();
        if (_waitingForPage) _batchCount = 0;
    }

    private void AppendRegion(
        Skeleton skeleton,
        Slot slot,
        RegionAttachment region,
        Color tint,
        float z,
        Float3 normal,
        Material? customMaterial)
    {
        EnsureWorld(8);
        region.ComputeWorldVertices(slot.Bone, _world, 0);
        Color32 color = PackColor(
            skeleton.R * slot.R * region.R * tint.R,
            skeleton.G * slot.G * region.G * tint.G,
            skeleton.B * slot.B * region.B * tint.B,
            skeleton.A * slot.A * region.A * tint.A,
            _activeSettings.PmaVertexColors);
        AppendVertices(slot, region.RendererObject, 8, QuadTriangles, QuadTriangles.Length, color, region.UVs, z, normal, customMaterial);
    }

    private void AppendMesh(
        Skeleton skeleton,
        Slot slot,
        MeshAttachment mesh,
        Color tint,
        float z,
        Float3 normal,
        Material? customMaterial)
    {
        int worldLength = mesh.WorldVerticesLength;
        EnsureWorld(worldLength);
        mesh.ComputeWorldVertices(slot, 0, worldLength, _world, 0);
        Color32 color = PackColor(
            skeleton.R * slot.R * mesh.R * tint.R,
            skeleton.G * slot.G * mesh.G * tint.G,
            skeleton.B * slot.B * mesh.B * tint.B,
            skeleton.A * slot.A * mesh.A * tint.A,
            _activeSettings.PmaVertexColors);
        int[] triangles = mesh.Triangles;
        AppendVertices(slot, mesh.RendererObject, worldLength, triangles, triangles.Length, color, mesh.UVs, z, normal, customMaterial);
    }

    private void AppendVertices(
        Slot slot,
        object? rendererObject,
        int worldLength,
        int[] triangles,
        int triangleLength,
        Color32 color,
        float[] uvs,
        float z,
        Float3 normal,
        Material? customMaterial)
    {
        Texture2D? texture = ResolveTexture(rendererObject);
        BlendMode blend = slot.Data.BlendMode;
        if (_batchOpen && (!ReferenceEquals(texture, _currentTexture)
            || blend != _currentBlend
            || !ReferenceEquals(customMaterial, _currentCustomMaterial)))
        {
            Flush();
        }
        if (!_batchOpen)
        {
            _currentTexture = texture;
            _currentBlend = blend;
            _currentCustomMaterial = customMaterial;
            _batchOpen = true;
        }

        float[] world = _world;
        float[] usedUvs = uvs;
        int[] usedTriangles = triangles;
        int usedTriangleLength = triangleLength;
        if (_clipper.IsClipping)
        {
            _clipper.ClipTriangles(world, worldLength, triangles, triangleLength, uvs);
            world = _clipper.ClippedVertices.Items;
            worldLength = _clipper.ClippedVertices.Count;
            usedUvs = _clipper.ClippedUVs.Items;
            usedTriangles = _clipper.ClippedTriangles.Items;
            usedTriangleLength = _clipper.ClippedTriangles.Count;
        }

        int addVerts = worldLength >> 1;
        if (addVerts <= 0 || usedTriangleLength < 3)
            return;

        bool tintBlack = _activeSettings.TintBlack;
        bool addNormals = _activeSettings.AddNormals;
        Float2 darkRg = tintBlack ? new Float2(slot.R2, slot.G2) : Float2.Zero;
        Float2 darkB = tintBlack ? new Float2(slot.B2, 0f) : Float2.Zero;

        EnsureOutput(_vertexCount + addVerts, _indexCount + usedTriangleLength, tintBlack, addNormals);
        int baseVertex = _vertexCount;
        for (int i = 0; i < addVerts; i++)
        {
            int src = i << 1;
            float vx = world[src];
            float vy = world[src + 1];
            _verts[baseVertex + i] = new Float3(vx, vy, z);
            _uvOut[baseVertex + i] = new Float2(usedUvs[src], usedUvs[src + 1]);
            _colors[baseVertex + i] = color;

            if (tintBlack)
            {
                _uv2Out[baseVertex + i] = darkRg;
                _uv3Out[baseVertex + i] = darkB;
            }
            if (addNormals)
            {
                _normalsOut[baseVertex + i] = normal;
            }

            if (vx < _boundsMin.X) _boundsMin.X = vx;
            if (vy < _boundsMin.Y) _boundsMin.Y = vy;
            if (z < _boundsMin.Z) _boundsMin.Z = z;
            if (vx > _boundsMax.X) _boundsMax.X = vx;
            if (vy > _boundsMax.Y) _boundsMax.Y = vy;
            if (z > _boundsMax.Z) _boundsMax.Z = z;
            _hasBounds = true;
        }

        for (int i = 0; i < usedTriangleLength; i++)
            _indices[_indexCount + i] = (uint)(baseVertex + usedTriangles[i]);

        _vertexCount += addVerts;
        _indexCount += usedTriangleLength;
    }

    private void Flush()
    {
        if (!_batchOpen || _vertexCount < 3 || _indexCount < 3)
        {
            _vertexCount = 0;
            _indexCount = 0;
            _batchOpen = false;
            return;
        }

        if (_batchCount == _batches.Length)
            Array.Resize(ref _batches, _batches.Length * 2);

        SpineMeshBatch batch = _batches[_batchCount];
        CopyExact(ref batch.Vertices, _verts, _vertexCount);
        CopyExact(ref batch.UVs, _uvOut, _vertexCount);
        CopyExact(ref batch.Colors, _colors, _vertexCount);
        CopyExact(ref batch.Indices, _indices, _indexCount);

        if (_activeSettings.TintBlack)
        {
            CopyExact(ref batch.UV2s!, _uv2Out, _vertexCount);
            CopyExact(ref batch.UV3s!, _uv3Out, _vertexCount);
        }
        else
        {
            batch.UV2s = null;
            batch.UV3s = null;
        }

        if (_activeSettings.AddNormals)
            CopyExact(ref batch.Normals!, _normalsOut, _vertexCount);
        else
            batch.Normals = null;

        batch.Texture = _currentTexture;
        batch.BlendMode = _currentBlend;
        batch.CustomMaterial = _currentCustomMaterial;
        _batches[_batchCount] = batch;
        _batchCount++;

        _vertexCount = 0;
        _indexCount = 0;
        _batchOpen = false;
    }

    private void EnsureWorld(int length)
    {
        if (_world.Length < length)
            _world = new float[length];
    }

    private void EnsureOutput(int verts, int indices, bool tintBlack, bool addNormals)
    {
        if (_verts.Length < verts)
        {
            int cap = Math.Max(verts, Math.Max(16, _verts.Length * 2));
            Array.Resize(ref _verts, cap);
            Array.Resize(ref _uvOut, cap);
            Array.Resize(ref _colors, cap);
        }

        if (tintBlack && _uv2Out.Length < verts)
        {
            int cap = Math.Max(verts, Math.Max(16, _uv2Out.Length * 2));
            Array.Resize(ref _uv2Out, cap);
            Array.Resize(ref _uv3Out, cap);
        }

        if (addNormals && _normalsOut.Length < verts)
        {
            int cap = Math.Max(verts, Math.Max(16, _normalsOut.Length * 2));
            Array.Resize(ref _normalsOut, cap);
        }

        if (_indices.Length < indices)
            Array.Resize(ref _indices, Math.Max(indices, Math.Max(24, _indices.Length * 2)));
    }

    private static void CopyExact<T>(ref T[] dest, T[] src, int count)
    {
        dest ??= [];
        if (dest.Length != count)
            dest = new T[count];
        Array.Copy(src, dest, count);
    }

    private Texture2D? ResolveTexture(object? rendererObject)
    {
        if (rendererObject is not AtlasRegion atlasRegion)
            return rendererObject as Texture2D;

        object? page = atlasRegion.page?.rendererObject;
        var texture = ResolvePageTexture(page);
        if (texture == null && page is Texture2D or AssetRef<Texture2D>) _waitingForPage = true;
        return texture;
    }

    internal static Texture2D? ResolvePageTexture(object? pageObject)
    {
        switch (pageObject)
        {
            case Texture2D texture:
                if (texture.AssetID != Guid.Empty)
                {
                    if (Application.IsPlaying) return new AssetRef<Texture2D>(texture.AssetID).Res;
                    AssetDatabase.Touch(texture.AssetID);
                    return AssetDatabase.Get(texture.AssetID) as Texture2D ?? texture;
                }

                return texture;
            case AssetRef<Texture2D> textureRef when textureRef.AssetID != Guid.Empty:
                if (Application.IsPlaying) return textureRef.Res;
                AssetDatabase.Touch(textureRef.AssetID);
                return AssetDatabase.Get(textureRef.AssetID) as Texture2D;
            default:
                return null;
        }
    }

    private static Color32 PackColor(float r, float g, float b, float a, bool premultiply)
    {
        a = Math.Clamp(a, 0f, 1f);
        float mult = premultiply ? a : 1f;
        return new Color32(
            (byte)(Math.Clamp(r, 0f, 1f) * mult * 255f),
            (byte)(Math.Clamp(g, 0f, 1f) * mult * 255f),
            (byte)(Math.Clamp(b, 0f, 1f) * mult * 255f),
            (byte)(a * 255f));
    }
}
