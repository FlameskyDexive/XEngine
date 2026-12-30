// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using XEngine.Echo;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.VirtualGeometry;
using XEngine.Vector;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Construct a portable fallback mesh, traversal table and independently compressed pages.
/// The full-resolution import cache is read-only. A mobile build uses smaller transfer units.</summary>
internal static class VirtualGeometryPageBuilder
{
    internal static byte[] Cook(byte[] payload, EchoObject echo, string content, bool handheld,
        Action<WorldPageInfo>? pageWritten = null)
    {
        using var source = Serializer.Deserialize<VirtualGeometryData>(echo)
            ?? throw new InvalidDataException("Could not decode virtual geometry");
        if (source.Levels.Length < 2 || source.DetailPageCount != 0) return payload;
        var layout = VirtualGeometrySystem.DescribeResources(source);
        int stride = layout.Layout.Size;
        var clusters = (VirtualGeometryCluster[])source.Clusters.Clone();
        var coarse = new bool[clusters.Length];
        foreach (int root in source.Hierarchy.Roots) coarse[root] = true;
        for (int s = 0; s < source.SubMeshCount; s++)
        {
            int selected = source.RayProxyLevel(s, out _, out _);
            if (selected < 0) continue;
            for (int l = selected; l < source.Levels.Length; l++)
            {
                ref readonly var level = ref source.Levels[l];
                int end = level.ClusterStart + level.ClusterCount;
                for (int c = level.ClusterStart; c < end; c++)
                    if (clusters[c].SubMesh == s) coarse[c] = true;
            }
        }
        int vertices = 0, indices = 0, maxVertices = 0;
        for (int i = 0; i < clusters.Length; i++)
        {
            ref readonly var cluster = ref clusters[i];
            maxVertices = Math.Max(maxVertices, cluster.VertexCount);
            if (!coarse[i]) continue;
            vertices = checked(vertices + cluster.VertexCount);
            indices = checked(indices + cluster.IndexCount);
        }
        if (vertices == source.Positions.Length) return payload;
        using var resident = new VirtualGeometryData
        {
            Positions = new Float3[vertices],
            Normals = source.HasNormals ? new Float3[vertices] : null,
            Tangents = source.HasTangents ? new Float4[vertices] : null,
            UV = source.HasUV ? new Float2[vertices] : null,
            UV2 = source.HasUV2 ? new Float2[vertices] : null,
            Colors = source.HasColors ? new Color[vertices] : null,
            Indices = new uint[indices], Clusters = clusters, Groups = source.Groups, Levels = source.Levels,
            SourceVertexCount = source.SourceVertexCount, SourceTriangleCount = source.SourceTriangleCount,
            Bounds = source.Bounds, SubMeshCount = source.SubMeshCount
        };

        int targetBytes = handheld ? 96 * 1024 : 256 * 1024;
        byte[] directory = new byte[checked(8 + clusters.Length * 8)];
        "VGS1"u8.CopyTo(directory);
        BinaryPrimitives.WriteInt32LittleEndian(directory.AsSpan(4), stride);
        var pages = new List<byte[]>();
        using var page = new MemoryStream(targetBytes);
        using var writer = new BinaryWriter(page);
        byte[] scratch = new byte[checked(maxVertices * stride)];
        int v = 0, t = 0;
        foreach (var level in source.Levels)
        {
            // A level boundary is a useful locality boundary. Fetching distant
            // parents must not drag in an unrelated page of leaf vertices.
            for (int i = level.ClusterStart; i < level.ClusterStart + level.ClusterCount; i++)
            {
                ref var c = ref clusters[i];
                var record = directory.AsSpan(8 + i * 8, 8);
                if (coarse[i])
                {
                    BinaryPrimitives.WriteInt32LittleEndian(record, -1);
                    Array.Copy(source.Positions, c.VertexStart, resident.Positions, v, c.VertexCount);
                    if (source.HasUV) Array.Copy(source.UV!, c.VertexStart, resident.UV!, v, c.VertexCount);
                    if (source.HasUV2) Array.Copy(source.UV2!, c.VertexStart, resident.UV2!, v, c.VertexCount);
                    if (source.HasNormals) Array.Copy(source.Normals!, c.VertexStart, resident.Normals!, v, c.VertexCount);
                    if (source.HasTangents) Array.Copy(source.Tangents!, c.VertexStart, resident.Tangents!, v, c.VertexCount);
                    if (source.HasColors) Array.Copy(source.Colors!, c.VertexStart, resident.Colors!, v, c.VertexCount);
                    for (int j = 0; j < c.IndexCount; j++)
                        resident.Indices[t + j] = checked((uint)(v + (int)source.Indices[c.IndexStart + j] - c.VertexStart));
                    c.VertexStart = v;
                    c.IndexStart = t;
                    v += c.VertexCount;
                    t += c.IndexCount;
                    continue;
                }

                int bytes = checked(c.VertexCount * stride + c.IndexCount * sizeof(ushort));
                if (page.Length > 0 && page.Length + bytes > targetBytes)
                {
                    pages.Add(page.ToArray());
                    page.SetLength(0);
                }
                BinaryPrimitives.WriteInt32LittleEndian(record, pages.Count);
                BinaryPrimitives.WriteInt32LittleEndian(record[4..], (int)page.Length);
                VirtualGeometrySystem.WriteVertexRange(source, layout, scratch, c.VertexStart, c.VertexCount);
                writer.Write(scratch.AsSpan(0, c.VertexCount * stride));
                for (int j = 0; j < c.IndexCount; j++)
                {
                    int index = (int)source.Indices[c.IndexStart + j] - c.VertexStart;
                    if ((uint)index >= (uint)c.VertexCount)
                        throw new InvalidDataException("Invalid local virtual geometry index");
                    writer.Write(checked((ushort)index));
                }
                c.IndexStart = c.VertexStart = -1;
            }
            if (page.Length > 0)
            {
                pages.Add(page.ToArray());
                page.SetLength(0);
            }
        }

        if (v != vertices || t != indices) throw new InvalidDataException("Incomplete resident cluster set");
        var archive = new WorldPageArchive(WorldPageArchive.Create(directory, pages));
        echo["VGPages"] = new EchoObject(BuildWorldPages.Extract(archive, content, pageWritten));
        echo["VGData"] = new EchoObject(Serializer.Serialize(resident)["VGData"].ByteArrayValue);
        return BuildWorldPages.Write(echo);
    }
}