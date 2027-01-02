// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

using XEngine.Echo;
using XEngine.Runtime.Build;
using XEngine.Vector;

using static XEngine.Runtime.VertexFormat;

namespace XEngine.Runtime.Resources;

/// <summary>
/// Engine-owned cooked triangle adjacency record persisted on <see cref="Mesh"/> so
/// <see cref="Mesh"/> carries no direct dependency on <c>Jitter2</c> and ILLink can trim
/// 3D physics cleanly when <c>XEngine.Features.EnablePhysics3D</c> is disabled.
/// </summary>
internal readonly record struct CookedCollisionTriangle(
    int IndexA,
    int IndexB,
    int IndexC,
    int NeighborA,
    int NeighborB,
    int NeighborC,
    Float3 Normal);

public enum IndexFormat : byte
{
    UInt16 = 0,
    UInt32 = 1
}

/// <summary>Serialized mesh-data compression strength used by model import settings.</summary>
public enum MeshCompressionLevel : byte
{
    Off = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

/// <summary>Defines a portion of a Mesh's index buffer as a submesh.</summary>
public struct SubMeshDescriptor
{
    public int IndexStart;
    public int IndexCount;
    public Topology Topology;

    public SubMeshDescriptor(int indexStart, int indexCount, Topology topology = Topology.Triangles)
    {
        IndexStart = indexStart;
        IndexCount = indexCount;
        Topology = topology;
    }
}

/// <summary>
/// A named morph target (blend shape). Holds one or more <see cref="BlendShapeFrame"/>s; a single
/// frame is the common case (glTF), multiple frames describe a progressive morph (FBX). Per-vertex
/// deltas are added to the base mesh, weighted by the renderer's blend-shape weight.
/// </summary>
public sealed class BlendShape
{
    public string Name = string.Empty;
    public BlendShapeFrame[] Frames = Array.Empty<BlendShapeFrame>();
}

/// <summary>
/// One frame of a <see cref="BlendShape"/>. <see cref="Weight"/> is the weight (0-100) at which this
/// frame is fully applied. Delta arrays are parallel to the mesh's vertices; normals/tangents are optional.
/// </summary>
public sealed class BlendShapeFrame
{
    public float Weight = 100f;
    public Float3[] DeltaVertices = Array.Empty<Float3>();
    public Float3[]? DeltaNormals;
    public Float3[]? DeltaTangents;
}

[CreateAssetMenu("Mesh", Extension = ".mesh", Order = 4)]
public class Mesh : EngineObject, ISerializable
{
    private const int CollisionCookFormatVersion = 1;
    private bool _isReadable = true;
    private bool _isWritable = true;

    /// <summary> Whether this mesh is readable by the CPU </summary>
    public bool isReadable { get { EnsureNotDisposed(); return _isReadable; } }

    /// <summary> Whether this mesh is writable </summary>
    public bool isWritable { get { EnsureNotDisposed(); return _isWritable; } }

    private AABB _bounds;

    /// <summary> The bounds of the mesh </summary>
    public AABB bounds { get { EnsureNotDisposed(); return _bounds; } internal set => _bounds = value; }

    /// <summary> The format of the indices for this mesh </summary>
    public IndexFormat IndexFormat
    {
        get { EnsureNotDisposed(); return indexFormat; }
        set
        {
            EnsureNotDisposed();
            if (isWritable == false) return;
            changed = true;
            indexFormat = value;
            indices = [];
        }
    }

    private bool _compressVertexData;
    private MeshCompressionLevel _meshCompressionLevel;

    internal void SetModelMeshCompression(MeshCompressionLevel level)
    {
        EnsureNotDisposed();
        if (level is not (MeshCompressionLevel.Off or MeshCompressionLevel.Low
            or MeshCompressionLevel.Medium or MeshCompressionLevel.High))
            throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown model mesh compression level.");
        _meshCompressionLevel = level;
    }

    private static CompressionLevel GetSerializationCompression(MeshCompressionLevel level) => level switch
    {
        MeshCompressionLevel.Low => CompressionLevel.Fastest,
        MeshCompressionLevel.Medium => CompressionLevel.Optimal,
        MeshCompressionLevel.High => CompressionLevel.SmallestSize,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Mesh compression must be enabled."),
    };

    private static byte[] CompressSerializedMeshData(byte[] source, MeshCompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, GetSerializationCompression(level), leaveOpen: true))
            compressor.Write(source);
        return output.ToArray();
    }

    private static byte[] DecompressSerializedMeshData(byte[] source, int expectedLength)
    {
        if (expectedLength < 0 || expectedLength > 1_073_741_824)
            throw new InvalidDataException("Compressed Mesh data has an invalid uncompressed length.");

        using var input = new MemoryStream(source, writable: false);
        using var decompressor = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(expectedLength);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = decompressor.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (output.Length > expectedLength - read)
                throw new InvalidDataException("Compressed Mesh data exceeds its declared uncompressed length.");
            output.Write(buffer, 0, read);
        }

        if (output.Length != expectedLength)
            throw new InvalidDataException("Compressed Mesh data does not match its declared uncompressed length.");
        return output.ToArray();
    }

    /// <summary>Pack bounded normals/tangents as SNORM16 and colors as UNORM8 on GPU upload.
    /// CPU streams, positions, UVs and skinning data retain their original precision.</summary>
    public bool CompressVertexData
    {
        get { EnsureNotDisposed(); return _compressVertexData; }
        set { EnsureNotDisposed(); if (!isWritable) return; _compressVertexData = value; changed = true; }
    }

    /// <summary> The mesh's primitive type </summary>
    public Topology MeshTopology
    {
        get { EnsureNotDisposed(); return meshTopology; }
        set
        {
            EnsureNotDisposed();
            if (isWritable == false) return;
            changed = true;
            meshTopology = value;
        }
    }

    private T[] CopyArray<T>(T[] source)
    {
        if (source == null)
            return [];
        var copy = new T[source.Length];
        for (int i = 0; i < source.Length; i++)
            copy[i] = source[i];
        return copy;
    }

    /// <summary>
    /// Sets or gets the current vertices.
    /// Getting depends on isReadable.
    /// Note: When setting, if the vertex count is different than previous, it'll reset all other vertex data fields.
    /// </summary>
    public Float3[] Vertices
    {
        get => ReadVertexData(vertices ?? []);
        set
        {
            EnsureNotDisposed();
            if (isWritable == false)
                return;
            bool needsReset = vertices == null || vertices.Length != value.Length;

            // Copy Vertices
            vertices = CopyArray(value);

            changed = true;
            if (needsReset)
            {
                normals = null;
                tangents = null;
                colors = null;
                colors32 = null;
                uv = null;
                uv2 = null;
                uv3 = null;
                uv4 = null;
                indices = null;
                // Blend-shape deltas are indexed by vertex; a vertex-count change invalidates them.
                _blendShapes = Array.Empty<BlendShape>();
                _morphDirty = true;
            }
        }
    }

    public Float3[] Normals
    {
        get => ReadVertexData(normals ?? []);
        set => WriteVertexData(ref normals, CopyArray(value), value.Length);
    }

    public Float4[] Tangents
    {
        get => ReadVertexData(tangents ?? []);
        set => WriteVertexData(ref tangents, CopyArray(value), value.Length);
    }

    public Color[] Colors
    {
        get => ReadVertexData(colors ?? []);
        set => WriteVertexData(ref colors, CopyArray(value), value.Length);
    }

    public Color32[] Colors32
    {
        get => ReadVertexData(colors32 ?? []);
        set => WriteVertexData(ref colors32, CopyArray(value), value.Length);
    }

    public Float2[] UV
    {
        get => ReadVertexData(uv ?? []);
        set => WriteVertexData(ref uv, CopyArray(value), value.Length);
    }

    public Float2[] UV2
    {
        get => ReadVertexData(uv2 ?? []);
        set => WriteVertexData(ref uv2, CopyArray(value), value.Length);
    }

    public Float2[] UV3
    {
        get => ReadVertexData(uv3 ?? []);
        set => WriteVertexData(ref uv3, CopyArray(value), value.Length);
    }

    public Float2[] UV4
    {
        get => ReadVertexData(uv4 ?? []);
        set => WriteVertexData(ref uv4, CopyArray(value), value.Length);
    }

    public uint[] Indices
    {
        get => ReadVertexData(indices ?? []);
        set => WriteVertexData(ref indices, CopyArray(value), value.Length, false);
    }

    public Float4[] BoneIndices
    {
        get => ReadVertexData(boneIndices ?? []);
        set => WriteVertexData(ref boneIndices, CopyArray(value), value.Length);
    }

    public Float4[] BoneWeights
    {
        get => ReadVertexData(boneWeights ?? []);
        set => WriteVertexData(ref boneWeights, CopyArray(value), value.Length);
    }

    public int VertexCount { get { EnsureNotDisposed(); return vertices?.Length ?? 0; } }
    public int IndexCount { get { EnsureNotDisposed(); return indices?.Length ?? 0; } }

    public GraphicsVertexArray? VertexArrayObject { get { EnsureNotDisposed(); return vertexArrayObject; } }
    public GraphicsBuffer VertexBuffer { get { EnsureNotDisposed(); return vertexBuffer; } }
    public GraphicsBuffer IndexBuffer { get { EnsureNotDisposed(); return indexBuffer; } }

    public bool HasNormals { get { EnsureNotDisposed(); return (normals?.Length ?? 0) > 0; } }
    public bool HasTangents { get { EnsureNotDisposed(); return (tangents?.Length ?? 0) > 0; } }
    public bool HasColors { get { EnsureNotDisposed(); return (colors?.Length ?? 0) > 0; } }
    public bool HasColors32 { get { EnsureNotDisposed(); return (colors32?.Length ?? 0) > 0; } }
    public bool HasUV { get { EnsureNotDisposed(); return (uv?.Length ?? 0) > 0; } }
    public bool HasUV2 { get { EnsureNotDisposed(); return (uv2?.Length ?? 0) > 0; } }
    public bool HasUV3 { get { EnsureNotDisposed(); return (uv3?.Length ?? 0) > 0; } }
    public bool HasUV4 { get { EnsureNotDisposed(); return (uv4?.Length ?? 0) > 0; } }

    public bool HasBoneIndices { get { EnsureNotDisposed(); return (boneIndices?.Length ?? 0) > 0; } }
    public bool HasBoneWeights { get { EnsureNotDisposed(); return (boneWeights?.Length ?? 0) > 0; } }

    private Float4x4[]? _bindPoses;
    private string[]? _boneNames;
    public Float4x4[]? BindPoses { get { EnsureNotDisposed(); return _bindPoses; } set { EnsureNotDisposed(); _bindPoses = value; } }
    public string[]? BoneNames { get { EnsureNotDisposed(); return _boneNames; } set { EnsureNotDisposed(); _boneNames = value; } }

    // ─────────────────────── Blend shapes (morph targets) ───────────────────────
    private BlendShape[] _blendShapes = Array.Empty<BlendShape>();

    // GPU morph delta textures, built lazily from _blendShapes. Each "layer" is one
    // BlendShapeFrame; deltas are laid out linearly as idx = layer * vertexCount + vertexID
    // and tiled into a 2D RGBA32F texture (width capped to MaxTextureSize).
    private Texture2D? _morphPosTex, _morphNrmTex, _morphTanTex;
    private int[] _morphLayerOffsets = Array.Empty<int>(); // per-shape starting layer
    private int _morphLayerCount;
    private int _morphTexWidth;
    private bool _morphDirty = true;

    /// <summary>The blend shapes (morph targets) on this mesh.</summary>
    public BlendShape[] BlendShapes
    {
        get => ReadVertexData(_blendShapes);
        set
        {
            EnsureNotDisposed();
            if (!isWritable) return;
            _blendShapes = value ?? Array.Empty<BlendShape>();
            _morphDirty = true;
        }
    }

    // Internal engine/editor consumers need the import-time CPU backing streams for rendering,
    // preview, morph uploads, and device recovery even when public script access is disabled.
    // These are intentionally not exposed through the public Mesh data properties.
    internal Float3[] VerticesForEngine { get { EnsureNotDisposed(); return vertices ?? []; } }
    internal Float3[] NormalsForEngine { get { EnsureNotDisposed(); return normals ?? []; } }
    internal Float4[] TangentsForEngine { get { EnsureNotDisposed(); return tangents ?? []; } }
    internal Color[] ColorsForEngine { get { EnsureNotDisposed(); return colors ?? []; } }
    internal Color32[] Colors32ForEngine { get { EnsureNotDisposed(); return colors32 ?? []; } }
    internal Float2[] UVForEngine { get { EnsureNotDisposed(); return uv ?? []; } }
    internal Float2[] UV2ForEngine { get { EnsureNotDisposed(); return uv2 ?? []; } }
    internal Float2[] UV3ForEngine { get { EnsureNotDisposed(); return uv3 ?? []; } }
    internal Float2[] UV4ForEngine { get { EnsureNotDisposed(); return uv4 ?? []; } }
    internal uint[] IndicesForEngine { get { EnsureNotDisposed(); return indices ?? []; } }
    internal Float4[] BoneIndicesForEngine { get { EnsureNotDisposed(); return boneIndices ?? []; } }
    internal Float4[] BoneWeightsForEngine { get { EnsureNotDisposed(); return boneWeights ?? []; } }
    internal BlendShape[] BlendShapesForEngine { get { EnsureNotDisposed(); return _blendShapes; } }

    /// <summary>
    /// Returns engine-owned CPU vertex/index streams for offline/editor baking (e.g. DotRecast
    /// NavMesh rasterization) without requiring public <see cref="isReadable"/> on every static FBX.
    /// </summary>
    internal bool TryGetBakeGeometry(out Float3[] outVertices, out uint[] outIndices)
    {
        if (IsDisposed || vertices is not { Length: > 0 } v || indices is not { Length: >= 3 } idx)
        {
            outVertices = [];
            outIndices = [];
            return false;
        }

        outVertices = v;
        outIndices = idx;
        return true;
    }

    /// <summary>Configures the imported mesh's public CPU read/write access without dropping
    /// engine-owned backing streams used by rendering and device recreation.</summary>
    internal void SetReadWriteEnabled(bool enabled)
    {
        EnsureNotDisposed();
        _isReadable = enabled;
        _isWritable = enabled;
    }

    public bool HasBlendShapes { get { EnsureNotDisposed(); return _blendShapes.Length > 0; } }
    public int BlendShapeCount { get { EnsureNotDisposed(); return _blendShapes.Length; } }

    public string GetBlendShapeName(int index)
    {
        EnsureNotDisposed();
        return (index >= 0 && index < _blendShapes.Length) ? _blendShapes[index].Name : string.Empty;
    }

    /// <summary>Index of the blend shape with the given name, or -1 if not found.</summary>
    public int GetBlendShapeIndex(string name)
    {
        EnsureNotDisposed();
        for (int i = 0; i < _blendShapes.Length; i++)
            if (_blendShapes[i].Name == name) return i;
        return -1;
    }

    public int GetBlendShapeFrameCount(int shapeIndex)
    {
        EnsureNotDisposed();
        return (shapeIndex >= 0 && shapeIndex < _blendShapes.Length) ? _blendShapes[shapeIndex].Frames.Length : 0;
    }

    public float GetBlendShapeFrameWeight(int shapeIndex, int frameIndex)
    {
        EnsureNotDisposed();
        if (shapeIndex < 0 || shapeIndex >= _blendShapes.Length) return 0f;
        var frames = _blendShapes[shapeIndex].Frames;
        return (frameIndex >= 0 && frameIndex < frames.Length) ? frames[frameIndex].Weight : 0f;
    }

    // GPU morph resources (valid after EnsureMorphTextures).
    public Texture2D? MorphPositionTexture { get { EnsureNotDisposed(); return _morphPosTex; } }
    public Texture2D? MorphNormalTexture { get { EnsureNotDisposed(); return _morphNrmTex; } }
    public Texture2D? MorphTangentTexture { get { EnsureNotDisposed(); return _morphTanTex; } }
    public bool MorphHasNormals { get { EnsureNotDisposed(); return _morphNrmTex != null; } }
    public bool MorphHasTangents { get { EnsureNotDisposed(); return _morphTanTex != null; } }
    public int MorphLayerCount { get { EnsureNotDisposed(); return _morphLayerCount; } }
    public int MorphTexWidth { get { EnsureNotDisposed(); return _morphTexWidth; } }

    /// <summary>Per-shape starting morph layer (parallel to <see cref="BlendShapes"/>; valid after <see cref="EnsureMorphTextures"/>).</summary>
    internal int[] MorphLayerOffsets => _morphLayerOffsets;

    /// <summary>Global morph-texture layer (row block) for a given shape's frame.</summary>
    public int GetMorphLayerIndex(int shapeIndex, int frameIndex)
    {
        EnsureNotDisposed();
        return _morphLayerOffsets[shapeIndex] + frameIndex;
    }

    /// <summary>Builds the GPU morph delta textures from the blend-shape data if dirty. Cheap no-op otherwise.</summary>
    public void EnsureMorphTextures()
    {
        EnsureNotDisposed();
        EnsureGpuDevice();
        if (!_morphDirty) return;
        BuildMorphTextures();
    }

    private void BuildMorphTextures()
    {
        _morphDirty = false;
        DisposeMorphTextures();
        _morphLayerCount = 0;

        if (_blendShapes.Length == 0 || vertices == null || vertices.Length == 0)
            return;

        // Layout + texel fill are pure math (MorphLayout) so they can be unit-tested without a GPU.
        var plan = MorphLayout.ComputePlan(_blendShapes, vertices.Length, Graphics.MaxTextureSize);
        if (plan.Overflows)
        {
            Debug.LogError($"[Mesh] Blend-shape morph data ({plan.LayerCount} layers x {plan.VertexCount} verts) exceeds the max texture size ({Graphics.MaxTextureSize}); morphs disabled for '{Name}'.");
            return;
        }
        if (plan.LayerCount == 0)
            return;

        _morphLayerOffsets = plan.LayerOffsets;
        _morphLayerCount = plan.LayerCount;
        _morphTexWidth = plan.TexWidth;

        var (pos, nrm, tan) = MorphLayout.BuildArrays(_blendShapes, plan);
        _morphPosTex = CreateMorphTexture(plan.TexWidth, plan.TexHeight, pos);
        if (nrm != null) _morphNrmTex = CreateMorphTexture(plan.TexWidth, plan.TexHeight, nrm);
        if (tan != null) _morphTanTex = CreateMorphTexture(plan.TexWidth, plan.TexHeight, tan);
    }

    private static Texture2D CreateMorphTexture(int width, int height, Float4[] data)
    {
        var tex = new Texture2D((uint)width, (uint)height, false, TextureImageFormat.Float4);
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        Graphics.SetWrapS(tex.Handle, TextureWrap.ClampToEdge);
        Graphics.SetWrapT(tex.Handle, TextureWrap.ClampToEdge);
        tex.SetData<Float4>(data.AsMemory());
        return tex;
    }

    private void DisposeMorphTextures()
    {
        _morphPosTex?.Dispose(); _morphPosTex = null;
        _morphNrmTex?.Dispose(); _morphNrmTex = null;
        _morphTanTex?.Dispose(); _morphTanTex = null;
    }

    // Submesh support: each submesh defines a range within the shared index buffer
    private List<SubMeshDescriptor> _subMeshes = new();

    /// <summary>Number of submeshes. Returns 1 if no submeshes defined (entire mesh is one submesh).</summary>
    public int SubMeshCount { get { EnsureNotDisposed(); return _subMeshes.Count > 0 ? _subMeshes.Count : 1; } }

    /// <summary>Get a submesh descriptor. If no submeshes defined, index 0 returns the full mesh range.</summary>
    public SubMeshDescriptor GetSubMesh(int index)
    {
        EnsureNotDisposed();
        if (_subMeshes.Count == 0)
            return new SubMeshDescriptor(0, indices?.Length ?? 0, meshTopology);
        return _subMeshes[index];
    }

    /// <summary>Set the number of submeshes.</summary>
    public void SetSubMeshCount(int count)
    {
        EnsureNotDisposed();
        while (_subMeshes.Count < count) _subMeshes.Add(default);
        while (_subMeshes.Count > count) _subMeshes.RemoveAt(_subMeshes.Count - 1);
        changed = true;
    }

    /// <summary>Set a submesh descriptor at the given index.</summary>
    public void SetSubMesh(int index, SubMeshDescriptor desc)
    {
        EnsureNotDisposed();
        if (index >= _subMeshes.Count) SetSubMeshCount(index + 1);
        _subMeshes[index] = desc;
        changed = true;
    }

    private bool _changed = true;
    // Setting changed=true bumps the geometry Version (changed=false on Upload does not), so every
    // existing mutation site advances Version without per-site edits.
    private bool changed
    {
        get => _changed;
        set
        {
            _changed = value;
            if (value)
            {
                _spritePose = _positionsOnly = false;
                _version++;
                _preBakeConvexCollisionMesh = false;
                _preBakeTriangleCollisionMesh = false;
                _preBakedCollisionTriangleVertices = null;
                _preBakedCollisionTriangles = null;
                _preBakedCollisionConvexVertices = null;
                BakedPhysics = null;
            }
        }
    }

    [SerializeIgnore] private uint _version = 1;

    /// <summary>
    /// Monotonic version that advances whenever the mesh's data changes (vertices, indices, topology,
    /// submeshes, ...). Mirrors <see cref="XEngine.Vector.Transform.Version"/>. Useful for invalidating
    /// caches derived from this mesh (e.g. baked physics meshes - see <see cref="PhysicsWorld.BakeMesh"/>).
    /// </summary>
    public uint Version { get { EnsureNotDisposed(); return _version; } }

    /// <summary>
    /// True if <see cref="Version"/> differs from <paramref name="lastVersion"/>; updates the reference
    /// to the current version so the next call compares against today's state.
    /// </summary>
    public bool HasChanged(ref uint lastVersion)
    {
        EnsureNotDisposed();
        if (_version == lastVersion) return false;
        lastVersion = _version;
        return true;
    }

    Float3[]? vertices;
    Float3[]? normals;
    Float4[]? tangents;
    Color[]? colors;
    Color32[]? colors32;
    Float2[]? uv;
    Float2[]? uv2;
    Float2[]? uv3;
    Float2[]? uv4;
    uint[]? indices;
    Float4[]? boneIndices;
    Float4[]? boneWeights;

    IndexFormat indexFormat = IndexFormat.UInt16;
    Topology meshTopology = Topology.Triangles;

    GraphicsVertexArray? vertexArrayObject;
    GraphicsBuffer vertexBuffer;
    GraphicsBuffer[]? vertexStreamBuffers;
    GraphicsBuffer indexBuffer;
    private RHI.IGraphicsDevice? _gpuDevice;

    // Instanced rendering - cached VAO and buffer (created lazily on first instanced draw)
    GraphicsVertexArray? instancedVAO;
    GraphicsBuffer? instanceBuffer;
    int instanceBufferCapacity = 0;

    // 2-slot inline cache mapping external persistent/ring instance buffers (e.g. StaticBatchRegistry
    // GPU-resident static buffer and RenderPipeline pre-pass dynamic ring buffer) to VAOs that share
    // this mesh's vertex/index buffers. Cleared whenever vertex/index buffers rebuild or dispose.
    GraphicsBuffer? _extInstBuf0;
    GraphicsVertexArray? _extInstVao0;
    GraphicsBuffer? _extInstBuf1;
    GraphicsVertexArray? _extInstVao1;
    bool _extInstEvictSlot1;

    // Track last uploaded state for buffer reuse optimization
    private int lastVertexCount = 0;
    private int lastIndexCount = 0;
    private VertexFormat lastVertexLayout = null;

    /// <summary>Cached physics bake (see <see cref="PhysicsWorld.BakeMesh"/>). Stored as object to avoid rooting Jitter2 when 3D physics is trimmed.</summary>
    internal object? BakedPhysics;

    private bool _preBakeConvexCollisionMesh;
    private bool _preBakeTriangleCollisionMesh;
    private int? _importedLodLevelCount;
    private Float3[]? _preBakedCollisionTriangleVertices;
    private CookedCollisionTriangle[]? _preBakedCollisionTriangles;
    private Float3[]? _preBakedCollisionConvexVertices;

    /// <summary>Whether this imported Mesh carries persisted convex collision input.</summary>
    public bool PreBakeConvexCollisionMesh => _preBakeConvexCollisionMesh;

    /// <summary>Whether this imported Mesh carries persisted triangle collision input.</summary>
    public bool PreBakeTriangleCollisionMesh => _preBakeTriangleCollisionMesh;

    /// <summary>
    /// Number of geometry LOD levels represented by this imported Mesh object, or null when the
    /// importer cannot establish it. This is import metadata only; it is not the number of
    /// sibling levels in an LODGroup or virtual-geometry cluster levels generated for the mesh.
    /// </summary>
    public int? ImportedLodLevelCount { get { EnsureNotDisposed(); return _importedLodLevelCount; } }

    internal Float3[]? PreBakedCollisionTriangleVertices => _preBakedCollisionTriangleVertices;
    internal CookedCollisionTriangle[]? PreBakedCollisionTriangles => _preBakedCollisionTriangles;
    internal Float3[]? PreBakedCollisionConvexVertices => _preBakedCollisionConvexVertices;

    /// <summary>Set source-reported model LOD metadata without changing geometry-derived caches.</summary>
    internal void SetImportedLodLevelCount(int? levelCount)
    {
        EnsureNotDisposed();
        if (levelCount is < 1)
            throw new ArgumentOutOfRangeException(nameof(levelCount), levelCount,
                "An imported LOD level count must be positive; use null when the source importer has no value.");
        _importedLodLevelCount = levelCount;
    }

    /// <summary>Set importer-owned collision data and invalidate derived physics caches.</summary>
    internal void SetModelCollisionBake(bool preBakeConvex, bool preBakeTriangle,
        Float3[]? triangleVertices, CookedCollisionTriangle[]? triangles, Float3[]? convexVertices)
    {
        EnsureNotDisposed();
        if (preBakeTriangle != (triangleVertices != null) || preBakeTriangle != (triangles != null))
            throw new ArgumentException("Cooked triangle mesh data must be present exactly when triangle pre-baking is enabled.", nameof(triangleVertices));
        if (preBakeConvex != (convexVertices != null))
            throw new ArgumentException("Convex collision data must be present exactly when convex pre-baking is enabled.", nameof(convexVertices));

        changed = true;
        _preBakeConvexCollisionMesh = preBakeConvex;
        _preBakeTriangleCollisionMesh = preBakeTriangle;
        _preBakedCollisionTriangleVertices = triangleVertices == null ? null : (Float3[])triangleVertices.Clone();
        _preBakedCollisionTriangles = triangles == null ? null : (CookedCollisionTriangle[])triangles.Clone();
        _preBakedCollisionConvexVertices = convexVertices == null ? null : (Float3[])convexVertices.Clone();
    }

    private static byte[] SerializeCollisionVertices(Float3[] vertices)
    {
        using MemoryStream stream = new(checked(sizeof(int) + vertices.Length * 3 * sizeof(float)));
        using BinaryWriter writer = new(stream);
        writer.Write(vertices.Length);
        for (int i = 0; i < vertices.Length; i++)
        {
            writer.Write(vertices[i].X);
            writer.Write(vertices[i].Y);
            writer.Write(vertices[i].Z);
        }
        return stream.ToArray();
    }

    private static Float3[] DeserializeCollisionVertices(EchoObject value, string key)
    {
        if (value.TagType != EchoType.ByteArray)
            throw new InvalidDataException($"{key} must be a byte array.");
        byte[] bytes = value.ByteArrayValue;
        if (bytes.Length < sizeof(int))
            throw new InvalidDataException($"{key} is truncated.");

        using MemoryStream stream = new(bytes, writable: false);
        using BinaryReader reader = new(stream);
        int count = reader.ReadInt32();
        long expectedBytes = sizeof(int) + (long)count * 3 * sizeof(float);
        if (count < 0 || expectedBytes != bytes.Length)
            throw new InvalidDataException($"{key} has an invalid vertex count or payload length.");

        Float3[] result = new Float3[count];
        for (int i = 0; i < count; i++)
        {
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();
            float z = reader.ReadSingle();
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                throw new InvalidDataException($"{key} contains a non-finite vertex.");
            result[i] = new Float3(x, y, z);
        }
        return result;
    }

    private static byte[] SerializeCookedTriangleMesh(Float3[] vertices, CookedCollisionTriangle[] triangles)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        writer.Write(vertices.Length);
        for (int i = 0; i < vertices.Length; i++)
        {
            writer.Write(vertices[i].X);
            writer.Write(vertices[i].Y);
            writer.Write(vertices[i].Z);
        }
        writer.Write(triangles.Length);
        for (int i = 0; i < triangles.Length; i++)
        {
            CookedCollisionTriangle triangle = triangles[i];
            writer.Write(triangle.IndexA);
            writer.Write(triangle.IndexB);
            writer.Write(triangle.IndexC);
            writer.Write(triangle.NeighborA);
            writer.Write(triangle.NeighborB);
            writer.Write(triangle.NeighborC);
            writer.Write(triangle.Normal.X);
            writer.Write(triangle.Normal.Y);
            writer.Write(triangle.Normal.Z);
        }
        return stream.ToArray();
    }

    private static void DeserializeCookedTriangleMesh(EchoObject value, out Float3[] vertices,
        out CookedCollisionTriangle[] triangles)
    {
        const string key = "BakedTriangleCollisionMesh";
        if (value.TagType != EchoType.ByteArray)
            throw new InvalidDataException($"{key} must be a byte array.");
        byte[] bytes = value.ByteArrayValue;
        if (bytes.Length < 2 * sizeof(int))
            throw new InvalidDataException($"{key} is truncated.");

        using MemoryStream stream = new(bytes, writable: false);
        using BinaryReader reader = new(stream);
        int vertexCount = reader.ReadInt32();
        if (vertexCount < 0 || sizeof(int) + (long)vertexCount * 3 * sizeof(float) + sizeof(int) > bytes.Length)
            throw new InvalidDataException($"{key} has an invalid vertex count or payload length.");
        vertices = new Float3[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();
            float z = reader.ReadSingle();
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                throw new InvalidDataException($"{key} contains a non-finite vertex.");
            vertices[i] = new Float3(x, y, z);
        }
        int triangleCount = reader.ReadInt32();
        long expectedBytes = stream.Position + (long)triangleCount * (6 * sizeof(int) + 3 * sizeof(float));
        if (triangleCount < 0 || expectedBytes != bytes.Length)
            throw new InvalidDataException($"{key} has an invalid triangle count or payload length.");
        triangles = new CookedCollisionTriangle[triangleCount];
        for (int i = 0; i < triangleCount; i++)
        {
            triangles[i] = new CookedCollisionTriangle(
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                new Float3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));
        }
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled)
            BakedPhysicsMesh.ValidateCookedTriangleMesh(vertices, triangles);
    }

    private static bool ReadOptionalBoolean(EchoObject owner, string key)
    {
        if (!owner.TryGet(key, out var value)) return false;
        if (value.TagType != EchoType.Bool)
            throw new InvalidDataException($"{key} must be a boolean.");
        return value.BoolValue;
    }

    public Mesh() { }

    public void Clear()
    {
        EnsureNotDisposed();
        vertices = null;
        normals = null;
        colors = null;
        colors32 = null;
        uv = null;
        uv2 = null;
        uv3 = null;
        uv4 = null;
        indices = null;
        tangents = null;
        boneIndices = null;
        boneWeights = null;

        changed = true;

        // Don't delete GPU buffers - they'll be reused on next Upload()
        // This is important for frequent regeneration (e.g., voxel engines, procedural meshes)
        // Buffers are only deleted when the mesh is disposed
    }

    // The owner updates a retained position array in place. Defer until the ordinary
    // post-cull Upload, and retain a pending full rebuild across any skipped frames.
    [SerializeIgnore] private bool _spritePose, _positionsOnly;

    internal void MarkSpritePose(AABB localBounds)
    {
        bool reuse = _spritePose && (!changed || _positionsOnly);
        bounds = localBounds;
        changed = true;
        _spritePose = true;
        _positionsOnly = reuse;
    }

    public void Upload()
    {
        EnsureNotDisposed();
        EnsureGpuDevice();
        if (changed == false && vertexArrayObject != null)
            return;

        if (_positionsOnly && vertexArrayObject != null && vertexStreamBuffers != null)
        {
            using var update = Graphics.GetCommandBuffer("Mesh.SpritePose");
            update.UpdateBuffer<Float3>(vertexStreamBuffers[0], vertices);
            Graphics.Submit(update);
            Rendering.RenderStats.RecordMeshVertexUpload(vertices.Length * 12, 0);
            Rendering.RenderStats.RecordSpriteSkinUpload(vertices.Length);
            changed = false;
            return;
        }
        changed = false;

        // Invalid geometry is a data problem, not a programmer error: it commonly comes from a
        // procedural or imported mesh mid edit. Uploading such a mesh is skipped (VAO stays null, so
        // callers that check VertexArrayObject simply do not draw it) and reported instead of
        // throwing into the render loop, which would take down the whole frame.
        if (vertices == null || vertices.Length == 0)
            { WarnUploadSkipped("mesh has no vertices"); return; }

        if (indices == null || indices.Length == 0)
            { WarnUploadSkipped("mesh has no indices"); return; }

        switch (meshTopology)
        {
            case Topology.Triangles:
                if (indices.Length % 3 != 0)
                    { WarnUploadSkipped($"triangle mesh index count {indices.Length} is not a multiple of 3"); return; }
                break;
            case Topology.TriangleStrip:
                if (indices.Length < 3)
                    { WarnUploadSkipped($"triangle strip mesh has {indices.Length} indices, needs at least 3"); return; }
                break;

            case Topology.Lines:
                if (indices.Length % 2 != 0)
                    { WarnUploadSkipped($"line mesh index count {indices.Length} is not a multiple of 2"); return; }
                break;

            case Topology.LineStrip:
                if (indices.Length < 2)
                    { WarnUploadSkipped($"line strip mesh has {indices.Length} indices, needs at least 2"); return; }
                break;
        }

        VertexFormat layout = GetVertexLayout(this);

        if (layout == null)
        {
            Debug.LogError($"[Mesh] Failed to get vertex layout for this mesh!");
            return;
        }

        byte[][] vertexBlobs;
        try
        {
            vertexBlobs = MakeVertexDataBlobs(layout);
        }
        catch (InvalidOperationException ex)
        {
            WarnUploadSkipped(ex.Message);
            return;
        }
        int floatStride = 12 + (HasUV ? 8 : 0) + (HasUV2 ? 8 : 0) + (HasUV3 ? 8 : 0) + (HasUV4 ? 8 : 0) + (HasNormals ? 12 : 0)
            + (HasColors || HasColors32 ? 16 : 0) + (HasTangents ? 16 : 0)
            + (HasBoneIndices ? 16 : 0) + (HasBoneWeights ? 16 : 0);
        int uploadedVertexBytes = 0;
        for (int i = 0; i < vertexBlobs.Length; i++)
            uploadedVertexBytes = checked(uploadedVertexBytes + vertexBlobs[i].Length);
        if (_spritePose) Rendering.RenderStats.RecordSpriteSkinUpload(vertices.Length);
        Rendering.RenderStats.RecordMeshVertexUpload(uploadedVertexBytes, (floatStride - layout.Size) * vertices.Length);

        // Check if we can reuse existing buffers
        bool canReuseVertexBuffers = vertexStreamBuffers != null
            && vertexStreamBuffers.Length == vertexBlobs.Length
            && lastVertexCount == vertices.Length
            && VertexLayoutMatches(lastVertexLayout, layout);
        bool canReuseIndexBuffer = indexBuffer != null && lastIndexCount == indices.Length;

        // Resource creation and reuse both flow through CommandBuffers submitted in
        // order: Graphics.CreateBuffer enqueues a create+upload CB, and reuses encode
        // an UpdateBuffer here. Any rendering CB submitted after this Upload is
        // guaranteed to see the new data because the executor preserves submit order.
        using var cmd = Graphics.GetCommandBuffer("Mesh.Upload");

        if (canReuseVertexBuffers)
        {
            for (int i = 0; i < vertexBlobs.Length; i++)
                cmd.UpdateBuffer<byte>(vertexStreamBuffers![i], vertexBlobs[i]);
        }
        else
        {
            DisposeVertexStreamBuffers();
            vertexStreamBuffers = new GraphicsBuffer[vertexBlobs.Length];
            for (int i = 0; i < vertexBlobs.Length; i++)
                vertexStreamBuffers[i] = Graphics.CreateBuffer(BufferType.VertexBuffer, vertexBlobs[i], true);
            vertexBuffer = vertexStreamBuffers[0];
            lastVertexCount = vertices.Length;
            lastVertexLayout = layout;
        }

        if (indexFormat == IndexFormat.UInt16)
        {
            ushort[] data = new ushort[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                if (indices[i] > ushort.MaxValue)
                    { WarnUploadSkipped($"index {indices[i]} exceeds the 16-bit range (use IndexFormat.UInt32)"); return; }
                data[i] = (ushort)indices[i];
            }

            if (canReuseIndexBuffer)
            {
                cmd.UpdateBuffer<ushort>(indexBuffer, data);
            }
            else
            {
                indexBuffer?.Dispose();
                indexBuffer = Graphics.CreateBuffer(BufferType.ElementsBuffer, data, true);
                lastIndexCount = indices.Length;
            }
        }
        else if (indexFormat == IndexFormat.UInt32)
        {
            if (canReuseIndexBuffer)
            {
                cmd.UpdateBuffer<uint>(indexBuffer, indices);
            }
            else
            {
                indexBuffer?.Dispose();
                indexBuffer = Graphics.CreateBuffer(BufferType.ElementsBuffer, indices, true);
                lastIndexCount = indices.Length;
            }
        }

        Graphics.Submit(cmd);

        // VAO recreation must come AFTER the upload submit so the create-VAO CB is
        // sequenced behind the buffer create/update CBs. CreateGLObject (run later on
        // the render thread) then binds buffers whose handles are already valid.
        if (!canReuseVertexBuffers || !canReuseIndexBuffer || vertexArrayObject == null)
        {
            vertexArrayObject?.Dispose();
            vertexArrayObject = Graphics.CreateVertexArray(layout, vertexStreamBuffers!, indexBuffer);
            instancedVAO?.Dispose();
            instancedVAO = null;
            DeferDisposeExternalInstanceVaos();
        }
    }

    /// <summary>Logs an upload skipped reason so <see cref="Upload"/> can bail without throwing into a
    /// render or update loop.</summary>
    private void WarnUploadSkipped(string reason)
        => Debug.LogWarning($"[Mesh] Upload skipped ({Name ?? "unnamed"}): {reason}");

    /// <summary>
    /// Ensures the instanced rendering VAO and buffer exist for this mesh with
    /// enough capacity for <paramref name="instanceCount"/> instances. Does NOT
    /// upload data caller must encode a <c>cmd.UpdateBuffer(instanceBuffer, ...)</c>
    /// in the same CommandBuffer as their <c>cmd.DrawIndexedInstanced</c> so the
    /// upload is sequenced against the draw.
    ///
    /// <para>
    /// The instanceBuffer is shared per-mesh across all InstancedMeshRenderables
    /// using this mesh. Multiple batches can encode different uploads + draws into
    /// one CommandBuffer; the executor processes them in order so each draw sees
    /// its own data. If <paramref name="instanceCount"/> exceeds current capacity,
    /// the old buffer is queued for DEFERRED dispose (after frame end) so previously
    /// encoded commands holding the old handle still execute against valid GL state.
    /// </para>
    /// </summary>
    /// <param name="instanceCount">Maximum number of instances this call needs to draw.</param>
    private static readonly VertexFormat s_instanceVertexFormat = new VertexFormat(new[]
    {
        new Element((VertexSemantic)8, VertexType.Float, 4, divisor: 1),  // ModelRow0
        new Element((VertexSemantic)9, VertexType.Float, 4, divisor: 1),  // ModelRow1
        new Element((VertexSemantic)10, VertexType.Float, 4, divisor: 1), // ModelRow2
        new Element((VertexSemantic)11, VertexType.Float, 4, divisor: 1), // ModelRow3
        new Element((VertexSemantic)12, VertexType.Float, 4, divisor: 1), // Color (RGBA)
        new Element((VertexSemantic)13, VertexType.Float, 4, divisor: 1), // CustomData
    });

    /// <param name="instanceBuf">Output: the instance buffer to upload data into via cmd.UpdateBuffer.</param>
    /// <returns>The instanced VAO to bind for drawing.</returns>
    public GraphicsVertexArray EnsureInstanceVAO(int instanceCount, out GraphicsBuffer instanceBuf)
    {
        EnsureNotDisposed();
        Upload();

        // Base upload was skipped (invalid geometry), so there is no VAO to instance from. Bail.
        if (vertexArrayObject == null)
        {
            instanceBuf = null;
            return null;
        }

        if (instanceBuffer == null || instanceCount > instanceBufferCapacity)
        {
            // Grow with 50% headroom to amortise resizes.
            instanceBufferCapacity = (int)(instanceCount * 1.5f);

            // Defer-dispose the old buffer: earlier batches in the SAME outer
            // CommandBuffer hold the old handle in their encoded opcodes, and
            // would crash if we deleted the GL object before those commands
            // executed. Graphics.FlushDeferredDisposes() runs at end of frame.
            if (instanceBuffer != null) Graphics.DeferDispose(instanceBuffer);
            if (instancedVAO != null) Graphics.DeferDispose(instancedVAO);

            // Create the buffer with placeholder data sized to capacity. Real
            // per-batch data is uploaded by the caller via cmd.UpdateBuffer.
            var placeholder = new Rendering.InstanceData[instanceBufferCapacity];
            instanceBuffer = Graphics.CreateBuffer(BufferType.VertexBuffer, placeholder, dynamic: true);
            instancedVAO = null;
        }

        if (instancedVAO == null)
        {
            var meshFormat = GetVertexLayout(this);
            instancedVAO = Graphics.CreateVertexArray(
                meshFormat,
                vertexStreamBuffers!,
                indexBuffer,
                s_instanceVertexFormat,
                instanceBuffer
            );
        }

        instanceBuf = instanceBuffer;
        return instancedVAO;
    }

    /// <summary>
    /// Returns a cached instanced <see cref="GraphicsVertexArray"/> binding this mesh's vertex/index
    /// buffers alongside an externally owned GPU-resident or pre-pass ring <paramref name="externalInstanceBuffer"/>.
    /// Avoids per-draw <c>UpdateBuffer</c> calls on a shared per-mesh buffer.
    /// </summary>
    internal GraphicsVertexArray? EnsureInstanceVAOForBuffer(GraphicsBuffer externalInstanceBuffer)
    {
        EnsureNotDisposed();
        Upload();

        if (vertexArrayObject == null || vertexStreamBuffers == null)
            return null;

        if (ReferenceEquals(_extInstBuf0, externalInstanceBuffer) && _extInstVao0 != null)
            return _extInstVao0;
        if (ReferenceEquals(_extInstBuf1, externalInstanceBuffer) && _extInstVao1 != null)
            return _extInstVao1;

        var meshFormat = GetVertexLayout(this);
        GraphicsVertexArray created = Graphics.CreateVertexArray(
            meshFormat,
            vertexStreamBuffers,
            indexBuffer,
            s_instanceVertexFormat,
            externalInstanceBuffer
        );

        if (_extInstVao0 == null)
        {
            _extInstBuf0 = externalInstanceBuffer;
            _extInstVao0 = created;
        }
        else if (_extInstVao1 == null)
        {
            _extInstBuf1 = externalInstanceBuffer;
            _extInstVao1 = created;
        }
        else if (!_extInstEvictSlot1)
        {
            Graphics.DeferDispose(_extInstVao0);
            _extInstBuf0 = externalInstanceBuffer;
            _extInstVao0 = created;
            _extInstEvictSlot1 = true;
        }
        else
        {
            Graphics.DeferDispose(_extInstVao1);
            _extInstBuf1 = externalInstanceBuffer;
            _extInstVao1 = created;
            _extInstEvictSlot1 = false;
        }

        return created;
    }

    private void DeferDisposeExternalInstanceVaos()
    {
        if (_extInstVao0 != null) Graphics.DeferDispose(_extInstVao0);
        if (_extInstVao1 != null) Graphics.DeferDispose(_extInstVao1);
        _extInstBuf0 = null;
        _extInstVao0 = null;
        _extInstBuf1 = null;
        _extInstVao1 = null;
        _extInstEvictSlot1 = false;
    }

    /// <summary>
    /// Assigns CPU streams by reference for per-frame generated meshes. The caller retains
    /// ownership; mutate in place and call <see cref="MarkGeometryChanged"/> or assign again
    /// before the next <see cref="Upload"/>.
    /// </summary>
    public void AssignStreams(Float3[] verts, Float2[] uvs, Color32[] colors, uint[] indices)
        => AssignStreams(verts, uvs, uv2: null, uv3: null, normals: null, colors, indices);

    /// <inheritdoc cref="AssignStreams(Float3[], Float2[], Color32[], uint[])"/>
    public void AssignStreams(Float3[] verts, Float2[] uvs, Float2[]? uv2, Color32[] colors, uint[] indices)
        => AssignStreams(verts, uvs, uv2, uv3: null, normals: null, colors, indices);

    /// <inheritdoc cref="AssignStreams(Float3[], Float2[], Color32[], uint[])"/>
    public void AssignStreams(Float3[] verts, Float2[] uvs, Float2[]? uv2, Float2[]? uv3, Float3[]? normals, Color32[] colors, uint[] indices)
    {
        EnsureNotDisposed();
        if (!isWritable) return;
        indexFormat = IndexFormat.UInt32;
        meshTopology = Topology.Triangles;
        vertices = verts;
        this.normals = normals;
        tangents = null;
        this.colors = null;
        colors32 = colors;
        uv = uvs;
        this.uv2 = uv2;
        this.uv3 = uv3;
        this.indices = indices;
        boneIndices = null;
        boneWeights = null;
        changed = true;
    }

    /// <summary>
    /// Assigns UI batch-page streams by reference. The page retains ownership of the arrays so a
    /// later in-place rewrite can mutate them and only bump Version.
    /// </summary>
    internal void AssignUiPageStreams(Float3[] verts, Float2[] uvs, Float2[]? uv2, Color32[] colors, uint[] indices)
        => AssignStreams(verts, uvs, uv2, colors, indices);

    /// <summary>
    /// Assigns dynamic procedural geometry streams (e.g., weapon/ribbon trails) by reference with
    /// precomputed bounds so steady-state rebuilds avoid redundant array copies and extra bounds loops.
    /// </summary>
    internal void AssignDynamicStreams(Float3[] verts, Float2[] uvs, Color[] cols, uint[] inds, AABB computedBounds)
    {
        EnsureNotDisposed();
        if (!isWritable) return;
        indexFormat = IndexFormat.UInt32;
        meshTopology = Topology.Triangles;
        vertices = verts;
        normals = null;
        tangents = null;
        colors = cols;
        colors32 = null;
        uv = uvs;
        uv2 = null;
        uv3 = null;
        uv4 = null;
        indices = inds;
        boneIndices = null;
        boneWeights = null;
        bounds = computedBounds;
        changed = true;
    }

    internal void MarkGeometryChanged()
    {
        EnsureNotDisposed();
        if (!isWritable) return;
        changed = true;
    }

    private bool VertexLayoutMatches(VertexFormat a, VertexFormat b)
        => a != null && a.HasSameLayout(b);

    public void RecalculateBounds()
    {
        EnsureNotDisposed();
        if (vertices == null)
            throw new ArgumentNullException();

        bool empty = true;
        Float3 minVec = Float3.One * float.MaxValue;
        Float3 maxVec = Float3.One * float.MinValue;
        foreach (Float3 ptVector in vertices)
        {
            minVec = Maths.Min(minVec, ptVector);
            maxVec = Maths.Max(maxVec, ptVector);

            empty = false;
        }
        if (empty)
            throw new ArgumentException();

        bounds = new AABB(minVec, maxVec);
    }

    public void RecalculateNormals()
    {
        EnsureNotDisposed();
        if (vertices == null || vertices.Length < 3) return;
        if (indices == null || indices.Length < 3) return;

        var normals = new Float3[vertices.Length];

        for (int i = 0; i < indices.Length; i += 3)
        {
            uint ai = indices[i];
            uint bi = indices[i + 1];
            uint ci = indices[i + 2];

            Float3 n = Float3.Normalize(Float3.Cross(
                vertices[bi] - vertices[ai],
                vertices[ci] - vertices[ai]
            ));

            normals[ai] += n;
            normals[bi] += n;
            normals[ci] += n;
        }

        for (int i = 0; i < vertices.Length; i++)
        {
            normals[i] = Float3.Normalize(normals[i]);
            if (float.IsNaN(normals[i].X) || float.IsNaN(normals[i].Y) || float.IsNaN(normals[i].Z))
                normals[i] = Float3.UnitY;
        }

        Normals = normals;
    }

    public void RecalculateTangents()
    {
        EnsureNotDisposed();
        if (vertices == null || vertices.Length < 3) return;
        if (indices == null || indices.Length < 3) return;
        if (uv == null) return;

        var tan1 = new Float3[vertices.Length]; // tangent accumulator
        var tan2 = new Float3[vertices.Length]; // bitangent accumulator (for handedness)

        for (int i = 0; i < indices.Length; i += 3)
        {
            uint ai = indices[i];
            uint bi = indices[i + 1];
            uint ci = indices[i + 2];

            Float3 edge1 = vertices[bi] - vertices[ai];
            Float3 edge2 = vertices[ci] - vertices[ai];

            Float2 deltaUV1 = uv[bi] - uv[ai];
            Float2 deltaUV2 = uv[ci] - uv[ai];

            float det = deltaUV1.X * deltaUV2.Y - deltaUV2.X * deltaUV1.Y;
            if (MathF.Abs(det) < 1e-8f)
                continue; // Degenerate UV triangle skip to avoid NaN

            float f = 1.0f / det;

            Float3 tangent;
            tangent.X = f * (deltaUV2.Y * edge1.X - deltaUV1.Y * edge2.X);
            tangent.Y = f * (deltaUV2.Y * edge1.Y - deltaUV1.Y * edge2.Y);
            tangent.Z = f * (deltaUV2.Y * edge1.Z - deltaUV1.Y * edge2.Z);

            Float3 bitangent;
            bitangent.X = f * (-deltaUV2.X * edge1.X + deltaUV1.X * edge2.X);
            bitangent.Y = f * (-deltaUV2.X * edge1.Y + deltaUV1.X * edge2.Y);
            bitangent.Z = f * (-deltaUV2.X * edge1.Z + deltaUV1.X * edge2.Z);

            tan1[ai] += tangent;  tan1[bi] += tangent;  tan1[ci] += tangent;
            tan2[ai] += bitangent; tan2[bi] += bitangent; tan2[ci] += bitangent;
        }

        var result = new Float4[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Float3 n = normals != null && i < normals.Length ? normals[i] : Float3.UnitY;
            Float3 t = tan1[i];

            // Gram-Schmidt orthogonalize: t' = normalize(t - n * dot(n, t))
            Float3 orthoT = Float3.Normalize(t - n * Float3.Dot(n, t));
            if (float.IsNaN(orthoT.X) || float.IsNaN(orthoT.Y) || float.IsNaN(orthoT.Z))
                orthoT = Float3.UnitX;

            // Handedness: sign of dot(cross(n, t), bitangent)
            float w = Float3.Dot(Float3.Cross(t, n), tan2[i]) < 0.0f ? -1.0f : 1.0f;

            result[i] = new Float4(orthoT.X, orthoT.Y, orthoT.Z, w);
        }

        Tangents = result;
    }

    #region Raytracing

    /// <summary>
    /// Tests if a ray intersects with this mesh.
    /// </summary>
    /// <param name="ray">The ray to test intersection with</param>
    /// <param name="hitDistance">The distance from ray origin to the closest hit point, if any</param>
    /// <param name="hitNormal">The normal vector at the hit point, if any</param>
    /// <returns>True if the ray intersects with the mesh, false otherwise</returns>
    public bool Raycast(Ray ray, out float hitDistance, out Float3 hitNormal)
    {
        EnsureNotDisposed();
        // Initialize out parameters
        hitDistance = float.MaxValue;
        hitNormal = Float3.Zero;

        // Make sure we have vertices and indices
        if (vertices == null || vertices.Length == 0 || indices == null || indices.Length == 0)
            return false;

        bool hit = false;

        // Iterate through triangles in the mesh
        for (int i = 0; i < indices.Length; i += 3)
        {
            // Ensure we have 3 indices for a triangle
            if (i + 2 >= indices.Length)
                break;

            // Get triangle vertices
            uint i1 = indices[i];
            uint i2 = indices[i + 1];
            uint i3 = indices[i + 2];

            // Ensure indices are within bounds
            if (i1 >= vertices.Length || i2 >= vertices.Length || i3 >= vertices.Length)
                continue;

            Float3 v1 = vertices[i1];
            Float3 v2 = vertices[i2];
            Float3 v3 = vertices[i3];

            // Test ray-triangle intersection
            if (ray.Intersects(new Triangle(v1, v2, v3), out float distance, out _, out _) && distance < hitDistance)
            {
                hit = true;
                hitDistance = distance;

                // Calculate normal at hit point (using cross product of triangle edges)
                if (HasNormals)
                {
                    // Use the average of the vertex normals if available
                    hitNormal = (normals[i1] + normals[i2] + normals[i3]) / 3.0f;
                }
                else
                {
                    // Calculate face normal using cross product
                    hitNormal = Float3.Normalize(
                        Float3.Cross(v2 - v1, v3 - v1)
                    );
                }
            }
        }

        return hit;
    }

    /// <summary>
    /// Tests if a ray intersects with this mesh.
    /// </summary>
    /// <param name="ray">The ray to test intersection with</param>
    /// <param name="hitDistance">The distance from ray origin to the hit point, if any</param>
    /// <returns>True if the ray intersects with the mesh, false otherwise</returns>
    public bool Raycast(Ray ray, out float hitDistance)
    {
        bool result = Raycast(ray, out hitDistance, out Float3 hitNormal);
        return result;
    }

    /// <summary>
    /// Tests if a ray intersects with this mesh.
    /// </summary>
    /// <param name="ray">The ray to test intersection with</param>
    /// <returns>True if the ray intersects with the mesh, false otherwise</returns>
    public bool Raycast(Ray ray)
    {
        return Raycast(ray, out float hitDistance);
    }

    #endregion

    public override void OnDispose() => DeleteGPUBuffers();

    // Mirrors ~Texture(): modern backends (Metal, D3D12, Vulkan, OpenGL) must retire GPU buffers
    // on the main graphics drain rather than the GC finalizer thread, and finalizers must never
    // throw (an unhandled exception in GC.RunFinalizers terminates the process abruptly).
    ~Mesh()
    {
        try
        {
            if (Graphics.IsHeadless) Dispose();
            else Graphics.DeferDispose(this);
        }
        catch { /* GPU handles may leak once at shutdown; never crash the process from a finalizer. */ }
    }

    private static Mesh fullScreenQuad;
    public static Mesh GetFullscreenQuad()
    {
        if (fullScreenQuad.IsValid()) return fullScreenQuad;
        Mesh mesh = new();
        mesh.vertices = new Float3[4];
        mesh.vertices[0] = new Float3(-1, -1, 0);
        mesh.vertices[1] = new Float3(1, -1, 0);
        mesh.vertices[2] = new Float3(-1, 1, 0);
        mesh.vertices[3] = new Float3(1, 1, 0);

        mesh.uv = new Float2[4];
        mesh.uv[0] = new Float2(0, 0);
        mesh.uv[1] = new Float2(1, 0);
        mesh.uv[2] = new Float2(0, 1);
        mesh.uv[3] = new Float2(1, 1);

        mesh.indices = [0, 2, 1, 2, 3, 1];

        fullScreenQuad = mesh;
        return mesh;
    }

    public static Mesh CreateSphere(float radius, int rings, int slices)
    {
        Mesh mesh = new();

        List<Float3> vertices = [];
        List<Float2> uvs = [];
        List<uint> indices = [];

        for (int i = 0; i <= rings; i++)
        {
            float v = 1 - (float)i / rings;
            float phi = v * MathF.PI;

            for (int j = 0; j <= slices; j++)
            {
                float u = (float)j / slices;
                float theta = u * MathF.PI * 2;

                float x = MathF.Sin(phi) * MathF.Cos(theta);
                float y = MathF.Cos(phi);
                float z = MathF.Sin(phi) * MathF.Sin(theta);

                vertices.Add(new Float3(x, y, z) * radius);
                uvs.Add(new Float2(u, v));
            }
        }

        for (int i = 0; i < rings; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                uint a = (uint)(i * (slices + 1) + j);
                uint b = (uint)(a + slices + 1);

                indices.Add(a);
                indices.Add(b);
                indices.Add(a + 1);

                indices.Add(b);
                indices.Add(b + 1);
                indices.Add(a + 1);
            }
        }

        mesh.vertices = [.. vertices];
        mesh.uv = [.. uvs];
        mesh.indices = [.. indices];

        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();

        return mesh;
    }

    public static Mesh CreateCube(Float3 size)
    {
        Mesh mesh = new();
        float x = (float)size.X / 2f;
        float y = (float)size.Y / 2f;
        float z = (float)size.Z / 2f;

        Float3[] vertices =
        [
            // Front face
            new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z),
            
            // Back face
            new(-x, -y, -z), new(x, -y, -z), new(x, y, -z), new(-x, y, -z),
            
            // Left face
            new(-x, -y, -z), new(-x, y, -z), new(-x, y, z), new(-x, -y, z),
            
            // Right face
            new(x, -y, z), new(x, y, z), new(x, y, -z), new(x, -y, -z),
            
            // Top face
            new(-x, y, z), new(x, y, z), new(x, y, -z), new(-x, y, -z),
            
            // Bottom face
            new(-x, -y, -z), new(x, -y, -z), new(x, -y, z), new(-x, -y, z)
        ];

        Float2[] uvs =
        [
            // Front face
            new(0, 0), new(1, 0), new(1, 1), new(0, 1),
            // Back face
            new(1, 0), new(0, 0), new(0, 1), new(1, 1),
            // Left face
            new(0, 0), new(1, 0), new(1, 1), new(0, 1),
            // Right face
            new(1, 0), new(1, 1), new(0, 1), new(0, 0),
            // Top face
            new(0, 1), new(1, 1), new(1, 0), new(0, 0),
            // Bottom face
            new(0, 0), new(1, 0), new(1, 1), new(0, 1)
        ];

        uint[] indices =
        [
            0, 1, 2, 0, 2, 3,       // Front face
            4, 6, 5, 4, 7, 6,       // Back face
            8, 10, 9, 8, 11, 10,    // Left face
            12, 14, 13, 12, 15, 14, // Right face
            16, 17, 18, 16, 18, 19, // Top face
            20, 21, 22, 20, 22, 23  // Bottom face
        ];

        mesh.vertices = vertices;
        mesh.uv = uvs;
        mesh.indices = indices;

        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();

        return mesh;
    }

    public static Mesh CreateCylinder(float radius, float length, int sliceCount)
    {
        // TODO: Test this hasn't been tested at all, just assumed it will work.
        Mesh mesh = new();

        List<Float3> vertices = [];
        List<Float2> uvs = [];
        List<uint> indices = [];

        float halfLength = length / 2.0f;

        // Create the vertices and UVs for the top and bottom circles
        for (int i = 0; i <= sliceCount; i++)
        {
            float angle = 2 * MathF.PI * i / sliceCount;
            float x = radius * MathF.Cos(angle);
            float z = radius * MathF.Sin(angle);

            // Top circle
            vertices.Add(new Float3(x, halfLength, z));
            uvs.Add(new Float2((float)i / sliceCount, 1));

            // Bottom circle
            vertices.Add(new Float3(x, -halfLength, z));
            uvs.Add(new Float2((float)i / sliceCount, 0));
        }

        // Add the center vertices for the top and bottom circles
        vertices.Add(new Float3(0, halfLength, 0));
        uvs.Add(new Float2(0.5f, 1));
        vertices.Add(new Float3(0, -halfLength, 0));
        uvs.Add(new Float2(0.5f, 0));

        int topCenterIndex = vertices.Count - 2;
        int bottomCenterIndex = vertices.Count - 1;

        // Create the indices for the sides of the cylinder
        for (int i = 0; i < sliceCount; i++)
        {
            int top1 = i * 2;
            int top2 = top1 + 2;
            int bottom1 = top1 + 1;
            int bottom2 = top2 + 1;

            if (i == sliceCount - 1)
            {
                top2 = 0;
                bottom2 = 1;
            }

            indices.Add((uint)top1);
            indices.Add((uint)top2);
            indices.Add((uint)bottom1);

            indices.Add((uint)bottom1);
            indices.Add((uint)top2);
            indices.Add((uint)bottom2);
        }

        // Create the indices for the top and bottom circles
        for (int i = 0; i < sliceCount; i++)
        {
            int top1 = i * 2;
            int top2 = (i == sliceCount - 1) ? 0 : top1 + 2;
            int bottom1 = top1 + 1;
            int bottom2 = (i == sliceCount - 1) ? 1 : bottom1 + 2;

            // Top circle
            indices.Add((uint)top1);
            indices.Add((uint)topCenterIndex);
            indices.Add((uint)top2);

            // Bottom circle
            indices.Add((uint)bottom2);
            indices.Add((uint)bottomCenterIndex);
            indices.Add((uint)bottom1);
        }

        mesh.vertices = [.. vertices];
        mesh.uv = [.. uvs];
        mesh.indices = [.. indices];

        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();

        return mesh;
    }

    /// <summary>
    /// Creates a capsule mesh (cylinder with hemisphere caps).
    /// </summary>
    /// <param name="radius">Radius of the capsule.</param>
    /// <param name="height">Total height of the capsule including the hemisphere caps.</param>
    /// <param name="slices">Number of subdivisions around the capsule.</param>
    /// <param name="stacks">Number of subdivisions along the height of the cylinder portion.</param>
    /// <returns>A new capsule mesh.</returns>
    public static Mesh CreateCapsule(float radius, float height, int slices = 16, int stacks = 4)
    {
        Mesh mesh = new();

        List<Float3> vertices = [];
        List<Float2> uvs = [];
        List<uint> indices = [];

        // Calculate cylinder height (total height minus the two hemisphere radii)
        float cylinderHeight = MathF.Max(0, height - 2 * radius);
        float halfCylinderHeight = cylinderHeight / 2.0f;

        // Generate vertices for the cylinder portion
        for (int i = 0; i <= stacks; i++)
        {
            float v = (float)i / stacks;
            float y = -halfCylinderHeight + cylinderHeight * v;

            for (int j = 0; j <= slices; j++)
            {
                float u = (float)j / slices;
                float angle = u * MathF.PI * 2;
                float x = radius * MathF.Cos(angle);
                float z = radius * MathF.Sin(angle);

                vertices.Add(new Float3(x, y, z));
                uvs.Add(new Float2(u, v * 0.5f + 0.25f)); // Middle 50% of UV space
            }
        }

        // Generate indices for cylinder
        int cylinderVertexCount = (stacks + 1) * (slices + 1);
        for (int i = 0; i < stacks; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                uint a = (uint)(i * (slices + 1) + j);
                uint b = (uint)(a + slices + 1);

                indices.Add(a);
                indices.Add(b);
                indices.Add(a + 1);

                indices.Add(b);
                indices.Add(b + 1);
                indices.Add(a + 1);
            }
        }

        // Generate top hemisphere (cap)
        int hemisphereStacks = (int)MathF.Max(2, stacks / 2);
        int topHemisphereStart = vertices.Count;

        for (int i = 0; i <= hemisphereStacks; i++)
        {
            float v = (float)i / hemisphereStacks;
            float phi = v * MathF.PI / 2; // 0 to PI/2 for top hemisphere

            for (int j = 0; j <= slices; j++)
            {
                float u = (float)j / slices;
                float theta = u * MathF.PI * 2;

                float x = radius * MathF.Sin(phi) * MathF.Cos(theta);
                float y = halfCylinderHeight + radius * MathF.Cos(phi);
                float z = radius * MathF.Sin(phi) * MathF.Sin(theta);

                vertices.Add(new Float3(x, y, z));
                uvs.Add(new Float2(u, 0.75f + v * 0.25f)); // Top 25% of UV space
            }
        }

        // Generate indices for top hemisphere
        for (int i = 0; i < hemisphereStacks; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                uint a = (uint)(topHemisphereStart + i * (slices + 1) + j);
                uint b = (uint)(a + slices + 1);

                indices.Add(a);
                indices.Add(a + 1);
                indices.Add(b);

                indices.Add(b);
                indices.Add(a + 1);
                indices.Add(b + 1);
            }
        }

        // Generate bottom hemisphere (cap)
        int bottomHemisphereStart = vertices.Count;

        for (int i = 0; i <= hemisphereStacks; i++)
        {
            float v = (float)i / hemisphereStacks;
            float phi = MathF.PI / 2 + v * MathF.PI / 2; // PI/2 to PI for bottom hemisphere

            for (int j = 0; j <= slices; j++)
            {
                float u = (float)j / slices;
                float theta = u * MathF.PI * 2;

                float x = radius * MathF.Sin(phi) * MathF.Cos(theta);
                float y = -halfCylinderHeight + radius * MathF.Cos(phi);
                float z = radius * MathF.Sin(phi) * MathF.Sin(theta);

                vertices.Add(new Float3(x, y, z));
                uvs.Add(new Float2(u, v * 0.25f)); // Bottom 25% of UV space
            }
        }

        // Generate indices for bottom hemisphere
        for (int i = 0; i < hemisphereStacks; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                uint a = (uint)(bottomHemisphereStart + i * (slices + 1) + j);
                uint b = (uint)(a + slices + 1);

                indices.Add(a);
                indices.Add(a + 1);
                indices.Add(b);

                indices.Add(b);
                indices.Add(a + 1);
                indices.Add(b + 1);
            }
        }

        mesh.vertices = [.. vertices];
        mesh.uv = [.. uvs];
        mesh.indices = [.. indices];

        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();

        return mesh;
    }

    /// <summary>
    /// Creates a cone mesh pointing up along the Y axis.
    /// </summary>
    /// <param name="radius">Radius of the cone base.</param>
    /// <param name="height">Height of the cone.</param>
    /// <param name="slices">Number of subdivisions around the cone.</param>
    /// <returns>A new cone mesh.</returns>
    public static Mesh CreateCone(float radius, float height, int slices = 16)
    {
        Mesh mesh = new();

        List<Float3> vertices = [];
        List<Float2> uvs = [];
        List<uint> indices = [];

        float halfHeight = height / 2.0f;

        // Apex vertex (top of cone)
        int apexIndex = 0;
        vertices.Add(new Float3(0, halfHeight, 0));
        uvs.Add(new Float2(0.5f, 1.0f));

        // Base center vertex (for base cap)
        int baseCenterIndex = 1;
        vertices.Add(new Float3(0, -halfHeight, 0));
        uvs.Add(new Float2(0.5f, 0.0f));

        // Generate vertices around the base circle
        for (int i = 0; i <= slices; i++)
        {
            float angle = 2 * MathF.PI * i / slices;
            float x = radius * MathF.Cos(angle);
            float z = radius * MathF.Sin(angle);
            float u = (float)i / slices;

            // Vertex for sides
            vertices.Add(new Float3(x, -halfHeight, z));
            uvs.Add(new Float2(u, 0.0f));
        }

        int baseStart = 2; // First base vertex index

        // Generate indices for cone sides (from apex to base)
        for (int i = 0; i < slices; i++)
        {
            indices.Add((uint)apexIndex);
            indices.Add((uint)(baseStart + i));
            indices.Add((uint)(baseStart + i + 1));
        }

        // Generate indices for base cap (circle at bottom)
        for (int i = 0; i < slices; i++)
        {
            indices.Add((uint)baseCenterIndex);
            indices.Add((uint)(baseStart + i + 1));
            indices.Add((uint)(baseStart + i));
        }

        mesh.vertices = [.. vertices];
        mesh.uv = [.. uvs];
        mesh.indices = [.. indices];

        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();

        return mesh;
    }

    public static Mesh CreateTriangle(Float3 a, Float3 b, Float3 c)
    {
        Mesh mesh = new();
        mesh.vertices = [a, b, c];
        mesh.indices = [0, 1, 2];
        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        return mesh;
    }

    private void EnsureGpuDevice()
    {
        // CPU mesh caches (including the fullscreen quad) can survive headless setup
        // or Graphics.Dispose/Initialize. Unchanged geometry still needs resources
        // created by the current device; old numeric handles may alias unrelated ones.
        if (ReferenceEquals(_gpuDevice, Graphics.Device)) return;
        DeleteGPUBuffers();
        _gpuDevice = Graphics.Device;
    }

    private void DisposeVertexStreamBuffers()
    {
        if (vertexStreamBuffers is { } streams)
        {
            for (int i = 0; i < streams.Length; i++)
                streams[i]?.Dispose();
        }
        else
        {
            // Mesh instances created before the stream array was populated still own
            // the legacy single-stream buffer through this field.
            vertexBuffer?.Dispose();
        }

        vertexStreamBuffers = null;
        vertexBuffer = null!;
    }

    private void DeleteGPUBuffers()
    {
        vertexArrayObject?.Dispose();
        vertexArrayObject = null;
        DisposeVertexStreamBuffers();
        indexBuffer?.Dispose();
        indexBuffer = null;
        _gpuDevice = null;
        lastVertexCount = 0;
        lastIndexCount = 0;
        lastVertexLayout = null;

        // Clean up instanced rendering resources
        instancedVAO?.Dispose();
        instancedVAO = null;
        instanceBuffer?.Dispose();
        instanceBuffer = null;
        instanceBufferCapacity = 0;
        _extInstVao0?.Dispose();
        _extInstVao0 = null;
        _extInstBuf0 = null;
        _extInstVao1?.Dispose();
        _extInstVao1 = null;
        _extInstBuf1 = null;
        _extInstEvictSlot1 = false;

        // Morph delta textures will be rebuilt from CPU blend-shape data on next use.
        DisposeMorphTextures();
        _morphDirty = true;
    }

    private T ReadVertexData<T>(T value)
    {
        EnsureNotDisposed();
        if (isReadable == false)
            throw new InvalidOperationException("Mesh is not readable");
        return value;
    }

    private void WriteVertexData<T>(ref T target, T value, int length, bool mustMatchLength = true)
    {
        EnsureNotDisposed();
        if (isWritable == false)
            throw new InvalidOperationException("Mesh is not writable");
        if ((value == null || length == 0 || length != (vertices?.Length ?? 0)) && mustMatchLength)
            throw new ArgumentException("Array length should match vertices length");
        changed = true;
        target = value;
    }

    internal static VertexFormat GetVertexLayout(Mesh mesh)
    {
        List<Element> elements = [new Element(VertexSemantic.Position, VertexType.Float, 3)];

        if (mesh.HasUV)
            elements.Add(new Element(VertexSemantic.TexCoord0, VertexType.Float, 2, stream: 1));

        if (mesh.HasUV2)
            elements.Add(new Element(VertexSemantic.TexCoord1, VertexType.Float, 2, stream: 1));

        if (mesh.HasUV3)
            elements.Add(new Element(VertexSemantic.TexCoord2, VertexType.Float, 2, stream: 1));

        if (mesh.HasUV4)
            elements.Add(new Element(VertexSemantic.TexCoord3, VertexType.Float, 2, stream: 1));

        // Only a CPU-skinned sprite needs frequent position-only updates. Keep
        // normal, color and tangent in the static UV stream for these meshes.
        byte attributes = mesh._spritePose ? (byte)1 : (byte)0;
        if (mesh.HasNormals)
            elements.Add(mesh._compressVertexData && CanPack(mesh.normals)
                ? new Element(VertexSemantic.Normal, VertexType.Short, 4, 0, true, attributes)
                : new Element(VertexSemantic.Normal, VertexType.Float, 3, 0, true, attributes));

        if (mesh.HasColors || mesh.HasColors32)
            elements.Add(mesh._compressVertexData && CanPackColors(mesh)
                ? new Element(VertexSemantic.Color, VertexType.UnsignedByte, 4, 0, true, attributes)
                : new Element(VertexSemantic.Color, VertexType.Float, 4, stream: attributes));

        if (mesh.HasTangents)
            elements.Add(mesh._compressVertexData && CanPack(mesh.tangents)
                ? new Element(VertexSemantic.Tangent, VertexType.Short, 4, 0, true, attributes)
                : new Element(VertexSemantic.Tangent, VertexType.Float, 4, 0, true, attributes));

        if (mesh.HasBoneWeights)
            elements.Add(new Element(VertexSemantic.BoneWeight, VertexType.Float, 4, stream: 2));

        if (mesh.HasBoneIndices)
            elements.Add(new Element(VertexSemantic.BoneIndex, VertexType.UnsignedInt, 4, stream: 2));

        return new VertexFormat([.. elements]);
    }

    private static bool Bounded(float v, float min = -1f) => float.IsFinite(v) && v >= min && v <= 1f;
    private static bool CanPack(Float3[] values)
    {
        foreach (var v in values) if (!Bounded(v.X) || !Bounded(v.Y) || !Bounded(v.Z)) return false;
        return true;
    }
    private static bool CanPack(Float4[] values)
    {
        foreach (var v in values) if (!Bounded(v.X) || !Bounded(v.Y) || !Bounded(v.Z) || !Bounded(v.W)) return false;
        return true;
    }
    private static bool CanPackColors(Mesh mesh)
    {
        if (!mesh.HasColors) return true;
        foreach (var c in mesh.colors)
            if (!Bounded(c.R, 0) || !Bounded(c.G, 0) || !Bounded(c.B, 0) || !Bounded(c.A, 0)) return false;
        return true;
    }

    internal byte[] MakeVertexDataBlob(VertexFormat layout)
    {
        byte[][] streams = MakeVertexDataBlobs(layout);
        if (streams.Length == 1) return streams[0];

        byte[] combined = new byte[checked(layout.Size * vertices.Length)];
        int combinedOffset = 0;
        for (int i = 0; i < streams.Length; i++)
        {
            streams[i].CopyTo(combined, combinedOffset);
            combinedOffset += streams[i].Length;
        }
        return combined;
    }

    internal byte[][] MakeVertexDataBlobs(VertexFormat layout)
    {
        byte[][] streams = new byte[layout.Streams.Length][];
        for (int i = 0; i < streams.Length; i++)
            streams[i] = new byte[checked(layout.Streams[i].Stride * vertices.Length)];

        Element positionElement = RequireVertexElement(layout, VertexSemantic.Position);
        Element? uvElement = FindVertexElement(layout, VertexSemantic.TexCoord0);
        Element? uv2Element = FindVertexElement(layout, VertexSemantic.TexCoord1);
        Element? uv3Element = FindVertexElement(layout, VertexSemantic.TexCoord2);
        Element? uv4Element = FindVertexElement(layout, VertexSemantic.TexCoord3);
        Element? normalElement = FindVertexElement(layout, VertexSemantic.Normal);
        Element? colorElement = FindVertexElement(layout, VertexSemantic.Color);
        Element? tangentElement = FindVertexElement(layout, VertexSemantic.Tangent);
        Element? boneWeightElement = FindVertexElement(layout, VertexSemantic.BoneWeight);
        Element? boneIndexElement = FindVertexElement(layout, VertexSemantic.BoneIndex);

        VertexElementWriter positionWriter = CreateVertexElementWriter(layout, streams, positionElement);
        VertexElementWriter uvWriter = HasUV
            ? CreateVertexElementWriter(layout, streams, uvElement)
            : default;
        VertexElementWriter uv2Writer = HasUV2
            ? CreateVertexElementWriter(layout, streams, uv2Element)
            : default;
        VertexElementWriter uv3Writer = HasUV3
            ? CreateVertexElementWriter(layout, streams, uv3Element)
            : default;
        VertexElementWriter uv4Writer = HasUV4
            ? CreateVertexElementWriter(layout, streams, uv4Element)
            : default;
        VertexElementWriter normalWriter = HasNormals
            ? CreateVertexElementWriter(layout, streams, normalElement)
            : default;
        VertexElementWriter colorWriter = HasColors || HasColors32
            ? CreateVertexElementWriter(layout, streams, colorElement)
            : default;
        VertexElementWriter tangentWriter = HasTangents
            ? CreateVertexElementWriter(layout, streams, tangentElement)
            : default;
        VertexElementWriter boneWeightWriter = HasBoneWeights
            ? CreateVertexElementWriter(layout, streams, boneWeightElement)
            : default;
        VertexElementWriter boneIndexWriter = HasBoneIndices
            ? CreateVertexElementWriter(layout, streams, boneIndexElement)
            : default;

        bool packedNormal = normalElement?.Type == VertexType.Short;
        bool packedTangent = tangentElement?.Type == VertexType.Short;
        bool packedColor = colorElement?.Type == VertexType.UnsignedByte;

        if (positionElement.Type != VertexType.Float || positionElement.Count != 3)
            throw new InvalidOperationException("Mesh positions require a Float32x3 vertex attribute.");
        if (HasBoneWeights && (boneWeightElement!.Type != VertexType.Float
                || boneWeightElement.Count != 4 || boneWeightElement.Stride != 16))
            throw new InvalidOperationException("Bone weights require a Float32x4 vertex attribute.");
        if (HasBoneIndices && (boneIndexElement!.Type != VertexType.UnsignedInt
                || boneIndexElement.Count != 4 || boneIndexElement.Stride != 16))
            throw new InvalidOperationException("Bone indices require a UInt32x4 vertex attribute.");

        for (int i = 0; i < vertices.Length; i++)
        {
            WriteFloat3(positionWriter.ForVertex(i), vertices[i]);
            if (HasUV) WriteFloat2(uvWriter.ForVertex(i), uv[i]);
            if (HasUV2) WriteFloat2(uv2Writer.ForVertex(i), uv2[i]);
            if (HasUV3) WriteFloat2(uv3Writer.ForVertex(i), uv3[i]);
            if (HasUV4) WriteFloat2(uv4Writer.ForVertex(i), uv4[i]);
            if (HasNormals)
            {
                Span<byte> destination = normalWriter.ForVertex(i);
                if (packedNormal) WriteSNorm16x4(destination, normals[i].X, normals[i].Y, normals[i].Z, 0);
                else WriteFloat3(destination, normals[i]);
            }
            if (HasColors || HasColors32)
            {
                Color c = HasColors ? colors[i] : (Color)colors32[i];
                Span<byte> destination = colorWriter.ForVertex(i);
                if (packedColor) WriteUNorm8x4(destination, c.R, c.G, c.B, c.A);
                else WriteFloat4(destination, c.R, c.G, c.B, c.A);
            }
            if (HasTangents)
            {
                var t = tangents[i];
                Span<byte> destination = tangentWriter.ForVertex(i);
                if (packedTangent) WriteSNorm16x4(destination, t.X, t.Y, t.Z, t.W);
                else WriteFloat4(destination, t.X, t.Y, t.Z, t.W);
            }
            if (HasBoneWeights) WriteFloat4(boneWeightWriter.ForVertex(i), boneWeights[i].X,
                boneWeights[i].Y, boneWeights[i].Z, boneWeights[i].W);
            if (HasBoneIndices)
            {
                Span<byte> destination = boneIndexWriter.ForVertex(i);
                Float4 source = boneIndices[i];
                WriteUInt32(destination, 0, ConvertBoneIndex(source.X));
                WriteUInt32(destination, 1, ConvertBoneIndex(source.Y));
                WriteUInt32(destination, 2, ConvertBoneIndex(source.Z));
                WriteUInt32(destination, 3, ConvertBoneIndex(source.W));
            }
        }
        return streams;

    }

    private static Element? FindVertexElement(VertexFormat layout, VertexSemantic semantic)
    {
        uint target = (uint)semantic;
        for (int i = 0; i < layout.Elements.Length; i++)
            if (layout.Elements[i].Semantic == target)
                return layout.Elements[i];
        return null;
    }

    private static Element RequireVertexElement(VertexFormat layout, VertexSemantic semantic)
        => FindVertexElement(layout, semantic)
            ?? throw new InvalidOperationException($"Mesh layout is missing the {semantic} vertex attribute.");

    private static VertexElementWriter CreateVertexElementWriter(VertexFormat layout, byte[][] streams, Element? element)
    {
        if (element is null)
            throw new InvalidOperationException("Mesh vertex layout is missing an attribute required by the mesh data.");
        int binding = layout.GetBindingIndex(element.Stream);
        return new VertexElementWriter(streams[binding], layout.GetStreamStride(element.Stream), element.Offset, element.Stride);
    }

    private readonly struct VertexElementWriter(byte[] buffer, int streamStride, int offset, int size)
    {
        private readonly byte[] _buffer = buffer;
        private readonly int _streamStride = streamStride;
        private readonly int _offset = offset;
        private readonly int _size = size;

        public Span<byte> ForVertex(int vertexIndex)
            => _buffer.AsSpan(checked(vertexIndex * _streamStride + _offset), _size);
    }

    private static void WriteFloat2(Span<byte> destination, Float2 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
    }

    private static void WriteFloat3(Span<byte> destination, Float3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], value.Z);
    }

    private static void WriteFloat4(Span<byte> destination, float x, float y, float z, float w)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, x);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], z);
        BinaryPrimitives.WriteSingleLittleEndian(destination[12..], w);
    }

    private static void WriteSNorm16x4(Span<byte> destination, float x, float y, float z, float w)
    {
        BinaryPrimitives.WriteInt16LittleEndian(destination, (short)MathF.Round(x * 32767f));
        BinaryPrimitives.WriteInt16LittleEndian(destination[2..], (short)MathF.Round(y * 32767f));
        BinaryPrimitives.WriteInt16LittleEndian(destination[4..], (short)MathF.Round(z * 32767f));
        BinaryPrimitives.WriteInt16LittleEndian(destination[6..], (short)MathF.Round(w * 32767f));
    }

    private static void WriteUNorm8x4(Span<byte> destination, float x, float y, float z, float w)
    {
        destination[0] = (byte)MathF.Round(x * 255f);
        destination[1] = (byte)MathF.Round(y * 255f);
        destination[2] = (byte)MathF.Round(z * 255f);
        destination[3] = (byte)MathF.Round(w * 255f);
    }

    private static void WriteUInt32(Span<byte> destination, int component, uint value)
        => BinaryPrimitives.WriteUInt32LittleEndian(destination[(component * 4)..], value);

    private static uint ConvertBoneIndex(float value)
    {
        if (!float.IsFinite(value) || value < 0 || value != MathF.Truncate(value) || (double)value > uint.MaxValue)
            throw new InvalidOperationException($"Bone index '{value}' cannot be represented as UInt32.");
        return (uint)value;
    }

    public void Serialize(ref EchoObject compoundTag, SerializationContext ctx)
    {
        compoundTag.Add("Name", new EchoObject(Name));
        if (_importedLodLevelCount is { } lodLevelCount)
            compoundTag.Add("ImportedLodLevelCount", new EchoObject(lodLevelCount));
        using (MemoryStream memoryStream = new())
        using (BinaryWriter writer = new(memoryStream))
        {
            writer.Write((byte)indexFormat);
            writer.Write((byte)meshTopology);

            writer.Write(vertices?.Length ?? 0);
            if (vertices != null)
            {
                foreach (Float3 vertex in vertices)
                {
                    writer.Write(vertex.X);
                    writer.Write(vertex.Y);
                    writer.Write(vertex.Z);
                }
            }

            writer.Write(normals?.Length ?? 0);
            if (normals != null)
            {
                foreach (Float3 normal in normals)
                {
                    writer.Write(normal.X);
                    writer.Write(normal.Y);
                    writer.Write(normal.Z);
                }
            }

            writer.Write(tangents?.Length ?? 0);
            if (tangents != null)
            {
                foreach (Float4 tangent in tangents)
                {
                    writer.Write(tangent.X);
                    writer.Write(tangent.Y);
                    writer.Write(tangent.Z);
                    writer.Write(tangent.W);
                }
            }

            writer.Write(colors?.Length ?? 0);
            if (colors != null)
            {
                foreach (Color color in colors)
                {
                    writer.Write(color.R);
                    writer.Write(color.G);
                    writer.Write(color.B);
                    writer.Write(color.A);
                }
            }

            writer.Write(colors32?.Length ?? 0);
            if (colors32 != null)
            {
                foreach (Color32 color in colors32)
                {
                    writer.Write(color.R);
                    writer.Write(color.G);
                    writer.Write(color.B);
                    writer.Write(color.A);
                }
            }

            writer.Write(uv?.Length ?? 0);
            if (uv != null)
            {
                foreach (Float2 uv in uv)
                {
                    writer.Write(uv.X);
                    writer.Write(uv.Y);
                }
            }

            writer.Write(uv2?.Length ?? 0);
            if (uv2 != null)
            {
                foreach (Float2 uv in uv2)
                {
                    writer.Write(uv.X);
                    writer.Write(uv.Y);
                }
            }

            writer.Write(indices?.Length ?? 0);
            if (indices != null)
            {
                foreach (uint index in indices)
                    writer.Write(index);
            }

            writer.Write(boneIndices?.Length ?? 0);
            if (boneIndices != null)
            {
                foreach (Float4 boneIndex in boneIndices)
                {
                    //writer.Write(boneIndex.red);
                    //writer.Write(boneIndex.green);
                    //writer.Write(boneIndex.blue);
                    //writer.Write(boneIndex.alpha);
                    writer.Write(boneIndex.X);
                    writer.Write(boneIndex.Y);
                    writer.Write(boneIndex.Z);
                    writer.Write(boneIndex.W);
                }
            }

            writer.Write(boneWeights?.Length ?? 0);
            if (boneWeights != null)
            {
                foreach (Float4 boneWeight in boneWeights)
                {
                    writer.Write(boneWeight.X);
                    writer.Write(boneWeight.Y);
                    writer.Write(boneWeight.Z);
                    writer.Write(boneWeight.W);
                }
            }

            writer.Write(BindPoses?.Length ?? 0);
            if (BindPoses != null)
            {
                foreach (Float4x4 bindPose in BindPoses)
                {
                    writer.Write(bindPose[0, 0]);
                    writer.Write(bindPose[0, 1]);
                    writer.Write(bindPose[0, 2]);
                    writer.Write(bindPose[0, 3]);

                    writer.Write(bindPose[1, 0]);
                    writer.Write(bindPose[1, 1]);
                    writer.Write(bindPose[1, 2]);
                    writer.Write(bindPose[1, 3]);

                    writer.Write(bindPose[2, 0]);
                    writer.Write(bindPose[2, 1]);
                    writer.Write(bindPose[2, 2]);
                    writer.Write(bindPose[2, 3]);

                    writer.Write(bindPose[3, 0]);
                    writer.Write(bindPose[3, 1]);
                    writer.Write(bindPose[3, 2]);
                    writer.Write(bindPose[3, 3]);
                }
            }

            writer.Write(BoneNames?.Length ?? 0);
            if (BoneNames != null)
            {
                foreach (string boneName in BoneNames)
                    writer.Write(boneName);
            }

            // Submeshes
            writer.Write(_subMeshes.Count);
            foreach (var sub in _subMeshes)
            {
                writer.Write(sub.IndexStart);
                writer.Write(sub.IndexCount);
                writer.Write((int)sub.Topology);
            }

            // Blend shapes (written after submeshes; older meshes simply lack this trailing block)
            writer.Write(_blendShapes.Length);
            foreach (var bs in _blendShapes)
            {
                writer.Write(bs.Name ?? string.Empty);
                writer.Write(bs.Frames.Length);
                foreach (var f in bs.Frames)
                {
                    writer.Write(f.Weight);
                    bool hasN = f.DeltaNormals != null;
                    bool hasT = f.DeltaTangents != null;
                    writer.Write(hasN);
                    writer.Write(hasT);
                    writer.Write(f.DeltaVertices.Length);
                    foreach (var d in f.DeltaVertices) { writer.Write(d.X); writer.Write(d.Y); writer.Write(d.Z); }
                    if (hasN) foreach (var d in f.DeltaNormals) { writer.Write(d.X); writer.Write(d.Y); writer.Write(d.Z); }
                    if (hasT) foreach (var d in f.DeltaTangents) { writer.Write(d.X); writer.Write(d.Y); writer.Write(d.Z); }
                }
            }

            byte[] meshData = memoryStream.ToArray();
            if (_meshCompressionLevel != MeshCompressionLevel.Off)
            {
                compoundTag.Add("MeshDataCompression", new EchoObject((int)_meshCompressionLevel));
                compoundTag.Add("MeshDataUncompressedLength", new EchoObject(meshData.Length));
                meshData = CompressSerializedMeshData(meshData, _meshCompressionLevel);
            }

            compoundTag.Add("CompressVertexData", new EchoObject(_compressVertexData));
            compoundTag.Add("IsReadable", new EchoObject(_isReadable));
            compoundTag.Add("IsWritable", new EchoObject(_isWritable));
            compoundTag.Add("MeshData", new EchoObject(meshData));
            if (uv3 is { Length: > 0 })
                compoundTag.Add("UV3Data", new EchoObject(SerializeFloat2Stream(uv3)));
            if (uv4 is { Length: > 0 })
                compoundTag.Add("UV4Data", new EchoObject(SerializeFloat2Stream(uv4)));
            compoundTag.Add("MeshType", new EchoObject((int)meshTopology));
            compoundTag.Add("MeshIndexFormat", new EchoObject((int)indexFormat));
            compoundTag.Add("BoundsMinX", new EchoObject(bounds.Min.X));
            compoundTag.Add("BoundsMinY", new EchoObject(bounds.Min.Y));
            compoundTag.Add("BoundsMinZ", new EchoObject(bounds.Min.Z));
            compoundTag.Add("BoundsMaxX", new EchoObject(bounds.Max.X));
            compoundTag.Add("BoundsMaxY", new EchoObject(bounds.Max.Y));
            compoundTag.Add("BoundsMaxZ", new EchoObject(bounds.Max.Z));
            compoundTag.Add("PreBakeConvexCollisionMesh", new EchoObject(_preBakeConvexCollisionMesh));
            compoundTag.Add("PreBakeTriangleCollisionMesh", new EchoObject(_preBakeTriangleCollisionMesh));
            if (_preBakeConvexCollisionMesh || _preBakeTriangleCollisionMesh)
            {
                compoundTag.Add("CollisionBakeDataVersion", new EchoObject(CollisionCookFormatVersion));
                if (_preBakedCollisionConvexVertices != null)
                    compoundTag.Add("BakedConvexCollisionVertices", new EchoObject(SerializeCollisionVertices(_preBakedCollisionConvexVertices)));
                if (_preBakedCollisionTriangleVertices != null && _preBakedCollisionTriangles != null)
                    compoundTag.Add("BakedTriangleCollisionMesh", new EchoObject(
                        SerializeCookedTriangleMesh(_preBakedCollisionTriangleVertices, _preBakedCollisionTriangles)));
            }
        }
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        // Optional for meshes written before display names were persisted.
        if (value.TryGet("Name", out var name)) Name = name.StringValue ?? string.Empty;
        _importedLodLevelCount = null;
        if (value.TryGet("ImportedLodLevelCount", out var lodLevelCount))
        {
            if (lodLevelCount.TagType != EchoType.Int || lodLevelCount.IntValue < 1)
                throw new InvalidDataException("ImportedLodLevelCount must be a positive integer.");
            _importedLodLevelCount = lodLevelCount.IntValue;
        }
        _compressVertexData = value.TryGet("CompressVertexData", out var compression) && compression.BoolValue;
        _isReadable = !value.TryGet("IsReadable", out var readable) || readable.TagType != EchoType.Bool || readable.BoolValue;
        _isWritable = value.TryGet("IsWritable", out var writable)
            ? writable.TagType != EchoType.Bool || writable.BoolValue
            : _isReadable;
        _meshCompressionLevel = MeshCompressionLevel.Off;
        byte[] meshData = value["MeshData"].ByteArrayValue;
        if (value.TryGet("MeshDataCompression", out var compressionMode))
        {
            if (compressionMode.TagType != EchoType.Int || compressionMode.IntValue is < 1 or > 3)
                throw new InvalidDataException("MeshDataCompression must be integer 1 (Low), 2 (Medium), or 3 (High).");
            if (!value.TryGet("MeshDataUncompressedLength", out var lengthTag) || lengthTag.TagType != EchoType.Int)
                throw new InvalidDataException("Compressed Mesh data is missing its uncompressed length.");
            _meshCompressionLevel = (MeshCompressionLevel)compressionMode.IntValue;
            meshData = DecompressSerializedMeshData(meshData, lengthTag.IntValue);
        }
        else if (value.TryGet("MeshDataUncompressedLength", out _))
        {
            throw new InvalidDataException("Mesh data has an uncompressed length without a compression mode.");
        }

        meshTopology = (Topology)value["MeshType"].IntValue;
        indexFormat = (IndexFormat)value["MeshIndexFormat"].IntValue;
        bounds = new AABB(
            new Float3(value["BoundsMinX"].FloatValue, value["BoundsMinY"].FloatValue, value["BoundsMinZ"].FloatValue),
            new Float3(value["BoundsMaxX"].FloatValue, value["BoundsMaxY"].FloatValue, value["BoundsMaxZ"].FloatValue)
        );

        using (MemoryStream memoryStream = new(meshData))
        using (BinaryReader reader = new(memoryStream))
        {
            indexFormat = (IndexFormat)reader.ReadByte();
            meshTopology = (Topology)reader.ReadByte();

            int vertexCount = reader.ReadInt32();
            vertices = new Float3[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                vertices[i] = new Float3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

            int normalCount = reader.ReadInt32();
            if (normalCount > 0)
            {
                normals = new Float3[normalCount];
                for (int i = 0; i < normalCount; i++)
                    normals[i] = new Float3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }

            int tangentCount = reader.ReadInt32();
            if (tangentCount > 0)
            {
                tangents = new Float4[tangentCount];
                for (int i = 0; i < tangentCount; i++)
                    tangents[i] = new Float4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }

            int colorCount = reader.ReadInt32();
            if (colorCount > 0)
            {
                colors = new Color[colorCount];
                for (int i = 0; i < colorCount; i++)
                    colors[i] = new Color(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }

            int color32Count = reader.ReadInt32();
            if (color32Count > 0)
            {
                colors32 = new Color32[color32Count];
                for (int i = 0; i < color32Count; i++)
                    colors32[i] = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
            }

            int uvCount = reader.ReadInt32();
            if (uvCount > 0)
            {
                uv = new Float2[uvCount];
                for (int i = 0; i < uvCount; i++)
                    uv[i] = new Float2(reader.ReadSingle(), reader.ReadSingle());
            }

            int uv2Count = reader.ReadInt32();
            if (uv2Count > 0)
            {
                uv2 = new Float2[uv2Count];
                for (int i = 0; i < uv2Count; i++)
                    uv2[i] = new Float2(reader.ReadSingle(), reader.ReadSingle());
            }

            int indexCount = reader.ReadInt32();
            if (indexCount > 0)
            {
                indices = new uint[indexCount];
                for (int i = 0; i < indexCount; i++)
                    indices[i] = reader.ReadUInt32();
            }

            int boneIndexCount = reader.ReadInt32();
            if (boneIndexCount > 0)
            {
                boneIndices = new Float4[boneIndexCount];
                for (int i = 0; i < boneIndexCount; i++)
                {
                    //boneIndices[i] = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                    boneIndices[i] = new Float4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }
            }

            int boneWeightCount = reader.ReadInt32();
            if (boneWeightCount > 0)
            {
                boneWeights = new Float4[boneWeightCount];
                for (int i = 0; i < boneWeightCount; i++)
                    boneWeights[i] = new Float4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }

            int BindPosesCount = reader.ReadInt32();
            if (BindPosesCount > 0)
            {
                BindPoses = new Float4x4[BindPosesCount];
                for (int i = 0; i < BindPosesCount; i++)
                {
                    var val = new Float4x4();

                    val[0, 0] = reader.ReadSingle();
                    val[0, 1] = reader.ReadSingle();
                    val[0, 2] = reader.ReadSingle();
                    val[0, 3] = reader.ReadSingle();

                    val[1, 0] = reader.ReadSingle();
                    val[1, 1] = reader.ReadSingle();
                    val[1, 2] = reader.ReadSingle();
                    val[1, 3] = reader.ReadSingle();

                    val[2, 0] = reader.ReadSingle();
                    val[2, 1] = reader.ReadSingle();
                    val[2, 2] = reader.ReadSingle();
                    val[2, 3] = reader.ReadSingle();

                    val[3, 0] = reader.ReadSingle();
                    val[3, 1] = reader.ReadSingle();
                    val[3, 2] = reader.ReadSingle();
                    val[3, 3] = reader.ReadSingle();

                    BindPoses[i] = val;
                }
            }

            // Try to read bone names
            int BoneNamesCount = reader.ReadInt32();
            if (BoneNamesCount > 0)
            {
                BoneNames = new string[BoneNamesCount];
                for (int i = 0; i < BoneNamesCount; i++)
                    BoneNames[i] = reader.ReadString();
            }

            // Try to read submeshes (may not exist in older mesh data)
            _subMeshes.Clear();
            if (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                try
                {
                    int subMeshCount = reader.ReadInt32();
                    for (int i = 0; i < subMeshCount; i++)
                    {
                        int start = reader.ReadInt32();
                        int count = reader.ReadInt32();
                        var topo = (Topology)reader.ReadInt32();
                        _subMeshes.Add(new SubMeshDescriptor(start, count, topo));
                    }
                }
                catch { /* Old format without submeshes ignore */ }
            }

            // Blend shapes (trailing block; absent in meshes serialized before morph support)
            _blendShapes = Array.Empty<BlendShape>();
            if (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                try
                {
                    int bsCount = reader.ReadInt32();
                    var list = new BlendShape[bsCount];
                    for (int i = 0; i < bsCount; i++)
                    {
                        var bs = new BlendShape { Name = reader.ReadString() };
                        int frameCount = reader.ReadInt32();
                        bs.Frames = new BlendShapeFrame[frameCount];
                        for (int fi = 0; fi < frameCount; fi++)
                        {
                            var f = new BlendShapeFrame { Weight = reader.ReadSingle() };
                            bool hasN = reader.ReadBoolean();
                            bool hasT = reader.ReadBoolean();
                            int dvCount = reader.ReadInt32();
                            f.DeltaVertices = new Float3[dvCount];
                            for (int v = 0; v < dvCount; v++)
                                f.DeltaVertices[v] = new Float3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                            if (hasN)
                            {
                                f.DeltaNormals = new Float3[dvCount];
                                for (int v = 0; v < dvCount; v++)
                                    f.DeltaNormals[v] = new Float3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                            }
                            if (hasT)
                            {
                                f.DeltaTangents = new Float3[dvCount];
                                for (int v = 0; v < dvCount; v++)
                                    f.DeltaTangents[v] = new Float3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                            }
                            bs.Frames[fi] = f;
                        }
                        list[i] = bs;
                    }
                    _blendShapes = list;
                    _morphDirty = true;
                }
                catch { /* Old format without blend shapes ignore */ }
            }

            if (value.TryGet("UV3Data", out var uv3Tag) && uv3Tag.TagType == EchoType.ByteArray)
                uv3 = DeserializeFloat2Stream(uv3Tag.ByteArrayValue);
            else
                uv3 = null;
            if (value.TryGet("UV4Data", out var uv4Tag) && uv4Tag.TagType == EchoType.ByteArray)
                uv4 = DeserializeFloat2Stream(uv4Tag.ByteArrayValue);
            else
                uv4 = null;

            changed = true;
        }

        // Load importer-owned data after marking the mesh geometry dirty. The changed setter clears
        // any cooked data from an earlier geometry version, so parsing this block first would erase it.
        _preBakeConvexCollisionMesh = ReadOptionalBoolean(value, "PreBakeConvexCollisionMesh");
        _preBakeTriangleCollisionMesh = ReadOptionalBoolean(value, "PreBakeTriangleCollisionMesh");
        _preBakedCollisionConvexVertices = value.TryGet("BakedConvexCollisionVertices", out var convexData)
            ? DeserializeCollisionVertices(convexData, "BakedConvexCollisionVertices") : null;
        if (value.TryGet("BakedTriangleCollisionMesh", out var triangleData))
            DeserializeCookedTriangleMesh(triangleData, out _preBakedCollisionTriangleVertices, out _preBakedCollisionTriangles);
        else
        {
            _preBakedCollisionTriangleVertices = null;
            _preBakedCollisionTriangles = null;
        }
        if (_preBakeConvexCollisionMesh != (_preBakedCollisionConvexVertices != null)
            || _preBakeTriangleCollisionMesh != (_preBakedCollisionTriangleVertices != null)
            || _preBakeTriangleCollisionMesh != (_preBakedCollisionTriangles != null))
            throw new InvalidDataException("Mesh collision bake flags do not match their persisted cooked data.");
        if (_preBakeConvexCollisionMesh || _preBakeTriangleCollisionMesh)
        {
            if (!value.TryGet("CollisionBakeDataVersion", out var version)
                || version.TagType != EchoType.Int || version.IntValue != CollisionCookFormatVersion)
                throw new InvalidDataException("Mesh collision bake data has an unsupported format version.");
        }
        else if (value.TryGet("CollisionBakeDataVersion", out _))
        {
            throw new InvalidDataException("Mesh collision bake data has a version but no enabled bake flags.");
        }
    }

    private static byte[] SerializeFloat2Stream(Float2[] values)
    {
        byte[] bytes = new byte[checked(values.Length * sizeof(float) * 2)];
        Span<float> dst = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        for (int i = 0; i < values.Length; i++)
        {
            dst[i * 2 + 0] = values[i].X;
            dst[i * 2 + 1] = values[i].Y;
        }
        return bytes;
    }

    private static Float2[] DeserializeFloat2Stream(byte[] bytes)
    {
        if (bytes.Length == 0 || (bytes.Length % (sizeof(float) * 2)) != 0)
            return [];
        ReadOnlySpan<float> src = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        int count = src.Length / 2;
        var result = new Float2[count];
        for (int i = 0; i < count; i++)
            result[i] = new Float2(src[i * 2 + 0], src[i * 2 + 1]);
        return result;
    }
}
