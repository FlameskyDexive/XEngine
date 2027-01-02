// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>Static indexed meshes with optional application data. XVBATCH1 reads
/// discrete cuts, XVBATCH2 reads hierarchies of independently refinable regions.
/// Cooked assets keep a complete root and all bounds available while pages stream.</summary>
public sealed class VirtualGeometryBatchData
{
    public static ReadOnlySpan<byte> Signature => "XVBATCH1"u8;
    public static ReadOnlySpan<byte> HierarchySignature => "XVBATCH2"u8;
    public static bool IsSource(ReadOnlySpan<byte> bytes)
        => bytes.StartsWith(Signature) || bytes.StartsWith(HierarchySignature);

    /// <summary>In v2, a level is a connected refinement group. Groups are
    /// child-first and the last group holds the complete resident frontier.</summary>
    public bool HasHierarchy { get; }
    public int RefinementCount { get; private set; }
    public long SourceTriangleCount { get; private set; }
    public static ReadOnlySpan<byte> PagedSignature => "XVBCOOK1"u8;
    private const int MaxVertices = 1 << 23;
    private const int MaxIndices = 1 << 25;

    /// <summary>Positions UNORM16x3 in the mesh bounds, UV half2 and normals UNORM10x3.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Vertex
    {
        public uint XY, Z, UV, Normal;
        public readonly Float3 Decode(Float3 low, Float3 extent)
            => low + extent * new Float3(XY & 65535, XY >> 16, Z & 65535) * (1f / 65535f);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Cluster { public Float3 Center; public float Radius, Count; }

    public sealed class Level
    {
        internal int VertexOffset, IndexOffset;
        internal int Group = -1;
        internal PageGroup? Page;
        public int Vertex => VertexOffset + (Page?.VertexBase ?? 0);
        public int First => IndexOffset + (Page?.IndexBase ?? 0);
        public bool Ready => Page == null || Page.Ready;
        public int Count { get; internal init; }
        public int ClusterBase { get; internal init; }
        public float Error { get; internal init; }
        public Float3 Center { get; internal init; }
        public float Radius { get; internal init; }
        public int Depth { get; internal init; }
        /// <summary>Child group replacing each cluster. A negative entry is source geometry.</summary>
        public int[] Refines { get; internal set; } = [];
        // A terminal group or a span with just one replacement never needs
        // a per-cluster walk in an unfiltered, coalesced cut. Derived when
        // loading the manifest, independent of geometry page residency.
        internal const int Mixed = -2;
        internal int CommonChild = Mixed;
        internal int[] Parents = [];
        public Cluster[] Clusters { get; internal init; } = [];
    }

    public sealed class Part
    {
        public int Slot { get; internal init; }
        public int VertexCount { get; internal init; }
        public Level[] Levels { get; internal init; } = [];
        /// <summary>Total indices at full fidelity, including terminal clusters in internal groups.</summary>
        public int SourceIndexCount { get; internal set; }

        /// <summary>Depth above the source represented by a single displayed cluster.</summary>
        public int ClusterDepth(Level group, int cluster)
        {
            if (group.Refines.Length == 0) return group.Depth;
            int child = group.Refines[cluster];
            return child < 0 ? 0 : Levels[child].Depth + 1;
        }

        public bool HasHierarchy => Levels.Length > 0 && Levels[^1].Refines.Length != 0;

        // Consecutive prefixes exploit child-first order without assuming errors
        // are sorted across siblings. The last group is always resident.
        internal const int BlockSize = 8;
        internal (float Radius, float Error)[] Prefixes { get; private set; } = [];

        internal void BuildPrefixes()
        {
            int n = (Levels.Length - 1) / BlockSize;
            if (n == 0) return;
            Prefixes = new (float, float)[n];
            Float3 center = Levels[^1].Center;
            float radius = 0, error = 0;
            for (int i = 0; i < n * BlockSize; ++i)
            {
                var group = Levels[i];
                Float3 d = group.Center - center;
                radius = MathF.Max(radius, MathF.Sqrt(Float3.Dot(d, d)) + group.Radius);
                error = MathF.Max(error, group.Error);
                if ((i + 1) % BlockSize == 0)
                    Prefixes[i / BlockSize] = (radius, error);
            }
        }
    }

    public sealed class Mesh
    {
        public string Name { get; internal init; } = "";
        public Float3 Low { get; internal init; }
        public Float3 Extent { get; internal init; }
        public Part[] Parts { get; internal init; } = [];
        /// <summary>Sphere about the decoded box center enclosing both the mesh
        /// and all cluster centers. Scale by the largest absolute instance axis
        /// before passing to VirtualGeometryOcclusion.MayHideCenters.</summary>
        public float BoundsRadius { get; internal set; }
    }

    // One atomic unit of residency. It can span several IO pages. A group is never
    // visible until both the vertex and index regions have been completely uploaded.
    internal sealed class PageGroup
    {
        public int First, Count, Vertices, Indices;
        public int VertexBase = -1, IndexBase = -1, Progress, Offset;
        public long Touched;
        public bool Ready => Progress == Count;
    }

    public int ClusterCount { get; private set; }
    public int PageCount => Archive?.Count ?? 0;
    public Mesh[] Meshes { get; }
    public Vertex[] Vertices { get; }
    public uint[] Indices { get; }
    public ReadOnlyMemory<byte> Payload { get; }
    internal WorldPageArchive? Archive { get; }
    internal PageGroup[] Groups { get; } = [];

    /// <summary>Reader starts at the first byte of application data.</summary>
    public BinaryReader OpenPayload() => new(Open(Payload));

    private static MemoryStream Open(ReadOnlyMemory<byte> memory)
    {
        if (!MemoryMarshal.TryGetArray(memory, out var segment)) throw new InvalidDataException();
        return new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false);
    }

    /// <summary>Use the editor's cached page artifact or the player's packed directory.</summary>
    public static VirtualGeometryBatchData FromAsset(TextAsset asset)
    {
        var preview = WorldPageArchive.Preview(asset);
        return new VirtualGeometryBatchData(asset.Bytes, null, preview);
    }

    public VirtualGeometryBatchData(byte[] source, IAssetStreamProvider? provider = null)
        : this(source, provider, null) { }

    private VirtualGeometryBatchData(byte[] source, IAssetStreamProvider? provider, WorldPageArchive? preview)
    {
        ArgumentNullException.ThrowIfNull(source);
        ReadOnlyMemory<byte> data = source;
        Archive = preview ?? (WorldPageArchive.HasSignature(source) ? new WorldPageArchive(source, provider) : null);
        bool cooked = Archive != null;
        if (Archive != null)
        {
            using var header = new BinaryReader(Open(Archive.Metadata));
            if (!header.ReadBytes(8).AsSpan().SequenceEqual(PagedSignature)) throw Invalid();
            byte[] tables = GC.AllocateUninitializedArray<byte>(Count(header, 512 << 20, 1));
            using var zip = new ZLibStream(header.BaseStream, CompressionMode.Decompress);
            zip.ReadExactly(tables);
            if (zip.ReadByte() != -1) throw Invalid();
            data = tables;
        }

        using var reader = new BinaryReader(Open(data));
        var format = reader.ReadBytes(8);
        if (!IsSource(format)) throw Invalid();
        HasHierarchy = format.AsSpan().SequenceEqual(HierarchySignature);
        Vertices = new Vertex[Count(reader, cooked ? MaxVertices : MaxVertices * 4, 1)];
        // The authoring DAG can exceed a single GPU binding. Cooked root
        // indices and individual page allocations still obey the device cap.
        Indices = new uint[Count(reader, cooked ? MaxIndices : MaxIndices * 4, 3)];
        Meshes = new Mesh[Count(reader, 65536, 1)];
        if (cooked)
        {
            Groups = new PageGroup[Count(reader, Archive!.Count)];
            int first = 0;
            for (int i = 0; i < Groups.Length; i++)
            {
                var group = Groups[i] = new PageGroup
                {
                    First = first, Count = Count(reader, Archive!.Count - first, 1),
                    Vertices = Count(reader, MaxVertices, 1), Indices = Count(reader, MaxIndices, 3)
                };
                long size = 0;
                for (int j = 0; j < group.Count; j++) size += Archive![first++].DecodedBytes;
                if (size != group.Vertices * 16L + group.Indices * 2L) throw Invalid();
            }
            if (first != Archive!.Count) throw Invalid();
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(Vertices.AsSpan()));
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(Indices.AsSpan()));
        }

        byte[] scratch = [];
        int vertex = 0, index = 0;
        for (int i = 0; i < Meshes.Length; i++)
        {
            var mesh = Meshes[i] = new Mesh
            {
                Name = Encoding.UTF8.GetString(reader.ReadBytes(Count(reader, 4096))),
                Low = Vector(reader), Extent = Vector(reader), Parts = new Part[Count(reader, 65536, 1)]
            };
            if (cooked)
            {
                ReadParts(reader, mesh, ref vertex, ref index);
                continue;
            }
            int size = Count(reader, 256 << 20, 1);
            int packed = Count(reader, data.Length - (int)reader.BaseStream.Position - 4, 1);
            if (scratch.Length < size) scratch = GC.AllocateUninitializedArray<byte>(size);
            using (var encoded = Open(data.Slice((int)reader.BaseStream.Position, packed)))
            using (var zip = new ZLibStream(encoded, CompressionMode.Decompress))
            {
                zip.ReadExactly(scratch.AsSpan(0, size));
                if (zip.ReadByte() != -1) throw Invalid();
            }
            reader.BaseStream.Position += packed;
            using var parts = new BinaryReader(Open(scratch.AsMemory(0, size)));
            ReadParts(parts, mesh, ref vertex, ref index);
            if (parts.BaseStream.Position != size) throw Invalid();
        }
        if (vertex != Vertices.Length || index != Indices.Length) throw Invalid();
        Payload = data[(int)reader.BaseStream.Position..];
    }

    private void ReadParts(BinaryReader r, Mesh mesh, ref int vertex, ref int index)
    {
        byte[]? shorts = null;
        Float3 pivot = mesh.Low + mesh.Extent * .5f;
        float radiusSquared = Float3.Dot(mesh.Extent, mesh.Extent) * .25f;
        for (int j = 0; j < mesh.Parts.Length; j++)
        {
            var part = mesh.Parts[j] = new Part
            {
                Slot = Count(r, 65535), VertexCount = Count(r, 65536, 1),
                Levels = new Level[Count(r, HasHierarchy ? 65536 : 16, 1)]
            };
            if (Archive == null)
            {
                if (part.VertexCount > Vertices.Length - vertex) throw Invalid();
                r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(Vertices.AsSpan(vertex, part.VertexCount)));
            }
            for (int node = 0; node < part.Levels.Length; node++)
            {
                var level = part.Levels[node] = new Level
                {
                    Count = Count(r, MaxIndices, 3), ClusterBase = ClusterCount,
                    Clusters = new Cluster[Count(r, 1 << 20, 1)], Error = r.ReadSingle(),
                    Center = HasHierarchy ? Vector(r) : default,
                    Radius = HasHierarchy ? r.ReadSingle() : 0,
                    Depth = HasHierarchy ? Count(r, 1024) : node,
                    VertexOffset = vertex, IndexOffset = index
                };
                if (level.Count % 3 != 0 || !float.IsFinite(level.Error) || level.Error < 0) throw Invalid();
                ClusterCount = checked(ClusterCount + level.Clusters.Length);
                r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(level.Clusters.AsSpan()));
                int total = 0;
                foreach (ref readonly var c in level.Clusters.AsSpan())
                {
                    if (!float.IsFinite(c.Center.X + c.Center.Y + c.Center.Z) ||
                        c.Count <= 0 || c.Count > 3 * VirtualGeometryBatch.ClusterTriangles ||
                        c.Count % 3f != 0 || !float.IsFinite(c.Radius) || c.Radius < 0) throw Invalid();
                    total = checked(total + (int)c.Count);
                    Float3 offset = c.Center - pivot;
                    radiusSquared = MathF.Max(radiusSquared, Float3.Dot(offset, offset));
                }
                if (total != level.Count) throw Invalid();
                if (HasHierarchy)
                {
                    if (!float.IsFinite(level.Center.X + level.Center.Y + level.Center.Z) ||
                        !float.IsFinite(level.Radius) || level.Radius < 0) throw Invalid();
                    level.Refines = new int[level.Clusters.Length];
                    r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(level.Refines.AsSpan()));
                    int firstChild = level.Refines[0];
                    if (!level.Refines.AsSpan().ContainsAnyExcept(firstChild)) level.CommonChild = firstChild;
                    for (int k = 0; k < level.Refines.Length; k++)
                    {
                        int child = level.Refines[k];
                        if (child == -1)
                        {
                            part.SourceIndexCount = checked(part.SourceIndexCount + (int)level.Clusters[k].Count);
                            continue;
                        }
                        // Topological ordering rules out cycles. A region can
                        // be split across several coarser groups. A child can
                        // only replace all its incoming edges together.
                        if ((uint)child >= (uint)node || part.Levels[child].Error > level.Error) throw Invalid();
                        ref int[] parents = ref part.Levels[child].Parents;
                        if (parents.Length == 0 || parents[^1] != node)
                        {
                            Array.Resize(ref parents, parents.Length + 1);
                            parents[^1] = node;
                        }
                    }
                }
                else if (node == 0) part.SourceIndexCount = level.Count;
                if (Archive != null)
                {
                    level.Group = r.ReadInt32();
                    if (level.Group < -1 || level.Group >= Groups.Length) throw Invalid();
                    if (level.Group >= 0) level.Page = Groups[level.Group];
                    int vc = level.Page?.Vertices ?? Vertices.Length;
                    int ic = level.Page?.Indices ?? Indices.Length;
                    level.VertexOffset = Count(r, vc - 1);
                    level.IndexOffset = Count(r, ic - level.Count);
                    if (level.Page != null) continue;
                    if (level.VertexOffset != vertex || level.IndexOffset != index || part.VertexCount > vc - vertex)
                        throw Invalid();
                }
                if (level.Count > Indices.Length - index) throw Invalid();
                var ids = Indices.AsSpan(index, level.Count);
                if (Archive == null)
                {
                    int size = level.Count * 2;
                    if (shorts == null || shorts.Length < size) shorts = GC.AllocateUninitializedArray<byte>(size);
                    r.BaseStream.ReadExactly(shorts.AsSpan(0, size));
                    var local = MemoryMarshal.Cast<byte, ushort>(shorts.AsSpan(0, size));
                    for (int n = 0; n < ids.Length; n++) ids[n] = local[n];
                }
                foreach (uint id in ids) if (id >= part.VertexCount) throw Invalid();
                index += level.Count;
            }
            if (part.SourceIndexCount == 0 || !part.Levels[^1].Ready) throw Invalid();
            SourceTriangleCount += part.SourceIndexCount / 3;
            if (HasHierarchy)
            {
                if (part.Levels[^1].Error != float.MaxValue) throw Invalid();
                for (int k = 0; k < part.Levels.Length - 1; k++)
                    if (part.Levels[k].Parents.Length == 0) throw Invalid();
                RefinementCount = checked(RefinementCount + part.Levels.Length - 1);
                part.BuildPrefixes();
            }
            vertex += part.VertexCount;
        }
        mesh.BoundsRadius = MathF.Sqrt(radiusSquared);
    }

    /// <summary>Build a compact, stable ray proxy from the permanent cut.</summary>
    public void BuildRayMesh(Mesh mesh, out Float3[] positions, out uint[] indices)
    {
        int maxPart = 0, count = 0;
        foreach (var part in mesh.Parts)
        {
            maxPart = Math.Max(maxPart, part.VertexCount);
            count = checked(count + part.Levels[^1].Count);
        }
        int[] remap = new int[maxPart];
        var points = new List<Float3>(count / 2);
        indices = new uint[count];
        int k = 0;
        foreach (var part in mesh.Parts)
        {
            Array.Fill(remap, -1, 0, part.VertexCount);
            var coarse = part.Levels[^1];
            foreach (uint local in Indices.AsSpan(coarse.First, coarse.Count))
            {
                if (remap[local] < 0)
                {
                    remap[local] = points.Count;
                    points.Add(Vertices[coarse.Vertex + local].Decode(mesh.Low, mesh.Extent));
                }
                indices[k++] = (uint)remap[local];
            }
        }
        positions = points.ToArray();
    }

    private static Float3 Vector(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    private static int Count(BinaryReader r, int max, int min = 0)
    {
        int n = r.ReadInt32();
        return n >= min && n <= max ? n : throw Invalid();
    }

    private static InvalidDataException Invalid() => new("Invalid virtual geometry batch");
}
