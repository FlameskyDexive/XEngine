// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using XEngine.Runtime.AssetStreaming;
using XEngine.Vector;
using Batch = XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;
using BatchStream = XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchStream;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Build independently placeable geometry cuts. The root cut of every
/// part is always resident. Small levels are packed together to reduce IO count
/// and a very large level can occupy multiple bounded transfers.</summary>
internal static class BatchGeometryPageBuilder
{
    private readonly record struct Placement(int Group, int Vertex, int Index);

    private sealed class Block
    {
        public readonly List<Batch.Vertex> Vertices = [];
        public readonly List<ushort> Indices = [];
        public int Size => checked(Vertices.Count * 16 + Indices.Count * 2);

        public int Write(List<byte[]> pages, int pageSize)
        {
            int start = pages.Count;
            var packed = new byte[Size];
            var v = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(Vertices));
            v.CopyTo(packed);
            MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(Indices)).CopyTo(packed.AsSpan(v.Length));
            for (int offset = 0; offset < packed.Length; offset += pageSize)
            {
                int length = Math.Min(pageSize, packed.Length - offset);
                pages.Add(length == packed.Length ? packed : packed.AsSpan(offset, length).ToArray());
            }
            return pages.Count - start;
        }
    }

    // Estimation and encoding walk exactly the same graph. A node with
    // several parents must only contribute to the address calculation once.
    private static void Visit(Batch batch, Action<Batch.Part, Batch.Level, bool> add)
    {
        foreach (var mesh in batch.Meshes)
        {
            int levels = 0;
            foreach (var part in mesh.Parts)
            {
                add(part, part.Levels[^1], true);
                levels = Math.Max(levels, part.Levels.Length);
            }
            if (batch.HasHierarchy)
            {
                // Visit neighbours in the refinement graph together. Shared
                // children have a single placement even with several parents.
                foreach (var part in mesh.Parts)
                {
                    int root = part.Levels.Length - 1;
                    var placed = new bool[root + 1];
                    var todo = new Stack<int>();
                    todo.Push(root);
                    while (todo.TryPop(out int id))
                    {
                        if (placed[id]) continue;
                        placed[id] = true;
                        var group = part.Levels[id];
                        if (id != root) add(part, group, false);
                        for (int i = group.Refines.Length - 1; i >= 0; i--)
                        {
                            int child = group.Refines[i];
                            if (child >= 0 && !placed[child]) todo.Push(child);
                        }
                    }
                }
                continue;
            }

            // Keep the submeshes of one LOD adjacent. The highest-detail cut is
            // independent from the others, so a close camera can request it directly.
            for (int k = 0; k < levels - 1; k++)
                foreach (var part in mesh.Parts)
                    if (k + 1 < part.Levels.Length) add(part, part.Levels[k], false);
        }
    }

    private static bool Split(int bytes, int indices, int targetSize, int pageSize) =>
        bytes != 0 && (bytes >= targetSize || indices * 2 >= pageSize / 2);

    // Estimate storage addresses before allocating page payloads. The same
    // source vertex is counted again at a block boundary. Resident parts
    // have private vertex remaps but share the initial index word stream.
    internal static bool Fits(Batch batch, int pageSize, int targetSize, int vertices, int words)
    {
        var seen = new int[65536];
        int epoch = 0, bytes = 0, indices = 0;
        long totalVertices = 0, rootIndices = 0, completeWords = 0;
        Batch.Part? previous = null;
        Visit(batch, (part, level, resident) =>
        {
            if (totalVertices > vertices || completeWords > words) return;
            if (!resident && Split(bytes, level.Count, targetSize, pageSize))
            {
                completeWords += (indices + 1L) / 2;
                bytes = indices = 0;
                previous = null;
            }
            if (resident || !batch.HasHierarchy || previous != part)
            {
                epoch++;
                previous = resident ? null : part;
            }
            long start = totalVertices;
            foreach (uint local in batch.Indices.AsSpan(level.First, level.Count))
            {
                if (seen[local] == epoch) continue;
                seen[local] = epoch;
                totalVertices++;
            }
            if (resident) rootIndices += level.Count;
            else
            {
                bytes += checked((int)(totalVertices - start) * 16 + level.Count * 2);
                indices += level.Count;
            }
        });
        return totalVertices <= vertices &&
            completeWords + (rootIndices + 1) / 2 + (indices + 1L) / 2 <= words;
    }

    internal static int SelectTarget(Batch batch, bool handheld, int pageSize, int vertices, int words)
    {
        int small = pageSize / 3;
        if (!batch.HasHierarchy) return small;
        int full = pageSize * 7 / 8;
        if (!handheld) return full;
        // Use the shortest bursts that can address the full hierarchy. If
        // even a two-page group cannot help, preserve fine-grained eviction.
        long count = batch.Indices.LongLength;
        if (count <= Math.Min(vertices, words) || count > words * 2L ||
            Fits(batch, pageSize, small, vertices, words)) return small;
        if (Fits(batch, pageSize, full, vertices, words)) return full;
        if (Fits(batch, pageSize, 2 * full, vertices, words)) return 2 * full;
        return small;
    }

    internal static byte[] Cook(byte[] source, bool handheld) =>
        Cook(source, handheld, BatchStream.VertexSlots, BatchStream.IndexWordsLimit);

    internal static byte[] Cook(byte[] source, bool handheld, int vertices, int words)
    {
        var batch = new Batch(source);
        int pageSize = handheld ? 128 << 10 : 384 << 10;
        int targetSize = SelectTarget(batch, handheld, pageSize, vertices, words);
        var roots = new Block();
        var placements = new Dictionary<Batch.Level, Placement>();
        var sizes = new Dictionary<Batch.Part, int>();
        var groups = new List<(int Count, int Vertices, int Indices)>();
        var pages = new List<byte[]>();
        var block = new Block();
        var remap = new int[65536];
        Batch.Part? remappedPart = null;
        int vertex = 0;

        void Flush()
        {
            if (block.Indices.Count == 0) return;
            groups.Add((block.Write(pages, pageSize), block.Vertices.Count, block.Indices.Count));
            block = new Block();
            remappedPart = null;
        }

        void Add(Batch.Part part, Batch.Level level, bool resident)
        {
            if (!resident && Split(block.Size, level.Count, targetSize, pageSize))
                Flush();
            var destination = resident ? roots : block;
            // Share identical source addresses across neighbouring regions
            // in one atomic page group. Vertex attributes remain bit-exact.
            // A new block or part starts its own 16-bit index address space.
            if (resident || !batch.HasHierarchy || remappedPart != part)
            {
                Array.Fill(remap, -1, 0, part.VertexCount);
                vertex = destination.Vertices.Count;
                remappedPart = resident ? null : part;
            }
            placements.Add(level, new Placement(resident ? -1 : groups.Count, vertex, destination.Indices.Count));
            foreach (uint local in batch.Indices.AsSpan(level.First, level.Count))
            {
                if (remap[local] == -1)
                {
                    remap[local] = destination.Vertices.Count - vertex;
                    destination.Vertices.Add(batch.Vertices[level.Vertex + local]);
                }
                destination.Indices.Add(checked((ushort)remap[local]));
            }
            if (resident) sizes.Add(part, destination.Vertices.Count - vertex);
        }

        Visit(batch, Add);
        Flush();

        using var tables = new MemoryStream();
        using var writer = new BinaryWriter(tables, Encoding.UTF8, leaveOpen: true);
        writer.Write(batch.HasHierarchy ? Batch.HierarchySignature : Batch.Signature);
        writer.Write(roots.Vertices.Count);
        writer.Write(roots.Indices.Count);
        writer.Write(batch.Meshes.Length);
        writer.Write(groups.Count);
        foreach (var g in groups)
        {
            writer.Write(g.Count);
            writer.Write(g.Vertices);
            writer.Write(g.Indices);
        }
        writer.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(roots.Vertices)));
        foreach (ushort id in roots.Indices) writer.Write((uint)id);
        void WriteVector(Float3 value)
        {
            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
        }
        foreach (var mesh in batch.Meshes)
        {
            byte[] name = Encoding.UTF8.GetBytes(mesh.Name);
            writer.Write(name.Length);
            writer.Write(name);
            WriteVector(mesh.Low);
            WriteVector(mesh.Extent);
            writer.Write(mesh.Parts.Length);
            foreach (var part in mesh.Parts)
            {
                writer.Write(part.Slot);
                writer.Write(sizes[part]);
                writer.Write(part.Levels.Length);
                foreach (var level in part.Levels)
                {
                    writer.Write(level.Count);
                    writer.Write(level.Clusters.Length);
                    writer.Write(level.Error);
                    if (batch.HasHierarchy)
                    {
                        WriteVector(level.Center);
                        writer.Write(level.Radius);
                        writer.Write(level.Depth);
                    }
                    writer.Write(MemoryMarshal.AsBytes(level.Clusters.AsSpan()));
                    if (batch.HasHierarchy) writer.Write(MemoryMarshal.AsBytes(level.Refines.AsSpan()));
                    var entry = placements[level];
                    writer.Write(entry.Group);
                    writer.Write(entry.Vertex);
                    writer.Write(entry.Index);
                }
            }
        }
        writer.Write(batch.Payload.Span);
        writer.Flush();
        using var metadata = new MemoryStream();
        using var header = new BinaryWriter(metadata, Encoding.UTF8, leaveOpen: true);
        header.Write(Batch.PagedSignature);
        header.Write(checked((int)tables.Length));
        using (var zip = new ZLibStream(metadata, CompressionLevel.Fastest, leaveOpen: true))
            zip.Write(tables.GetBuffer().AsSpan(0, (int)tables.Length));
        return WorldPageArchive.Create(metadata.GetBuffer().AsSpan(0, (int)metadata.Length), pages);
    }
}
