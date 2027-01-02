// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.IO;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering.VirtualGeometry;

namespace XEngine.Runtime.VirtualGeometry;

/// <summary>Every record describes the complete vertex and local index data of one cluster.
/// The hierarchy and every root remain usable before the first page arrives.</summary>
internal sealed class VirtualGeometryStream
{
    internal readonly byte[] Directory;
    internal readonly WorldPageArchive Archive;
    internal readonly int Stride;
    private readonly int[] _page;
    private readonly int[] _offset;
    private readonly int _maxSlotBytes;
    private readonly int _maxSlots;

    internal VirtualGeometryStream(byte[] directory, VirtualGeometryData data)
    {
        Directory = directory;
        Archive = new WorldPageArchive(directory);
        var table = Archive.Metadata.Span;
        int count = data.Clusters.Length;
        if (table.Length != 8L + 8L * count || !table[..4].SequenceEqual("VGS1"u8))
            throw new InvalidDataException("Invalid virtual geometry page table");
        Stride = BinaryPrimitives.ReadInt32LittleEndian(table[4..]);
        if (Stride != VirtualGeometrySystem.DescribeResources(data).Layout.Size)
            throw new InvalidDataException("Incompatible vertex format in virtual geometry pages");
        _page = new int[count];
        _offset = new int[count];
        int maxVertices = 0, maxIndices = 0;
        var parent = data.Hierarchy.Parent;
        for (int i = 0; i < count; i++)
        {
            ref readonly var cluster = ref data.Clusters[i];
            int page = _page[i] = BinaryPrimitives.ReadInt32LittleEndian(table[(8 + i * 8)..]);
            int start = _offset[i] = BinaryPrimitives.ReadInt32LittleEndian(table[(12 + i * 8)..]);
            maxVertices = Math.Max(maxVertices, cluster.VertexCount);
            maxIndices = Math.Max(maxIndices, cluster.IndexCount);
            if (cluster.ChildGroupsCount == 0) _maxSlots++;
            if (cluster.VertexCount <= 0 || cluster.IndexCount <= 0 || cluster.IndexCount % 3 != 0)
                throw new InvalidDataException("Invalid virtual geometry cluster size");
            if (page == -1)
            {
                if (cluster.VertexStart < 0 || cluster.VertexStart > data.Positions.Length - cluster.VertexCount
                    || cluster.IndexStart < 0 || cluster.IndexStart > data.Indices.Length - cluster.IndexCount)
                    throw new InvalidDataException("Missing resident virtual geometry");
            }
            else if ((uint)page >= (uint)Archive.Count || parent[i] < 0 || start < 0 ||
                     start + (long)cluster.VertexCount * Stride + (long)cluster.IndexCount * 2 > Archive[page].DecodedBytes)
                throw new InvalidDataException("Invalid cluster page or missing resident root");
        }
        _maxSlotBytes = checked(maxVertices * Stride + maxIndices * sizeof(uint));
    }

    // A cut cannot have more members than leaves. Keep a per-instance bound within the
    // shared camera budget and guarantee enough slots for complete root coverage.
    internal int SlotLimit(long poolBytes, int roots, int manualLimit)
    {
        int possible = (int)Math.Clamp(poolBytes / _maxSlotBytes, roots, _maxSlots);
        return manualLimit > 0 ? Math.Clamp(manualLimit, roots, possible) : possible;
    }

    internal bool IsPaged(int cluster) => _page[cluster] >= 0;

    internal bool ChildrenReady(VirtualGeometryData data, in VirtualGeometryCluster cluster,
        WorldPageCache? cache, int priority)
    {
        bool ready = true;
        int previous = -1;
        for (int g = 0; g < cluster.ChildGroupsCount; g++)
        {
            ref readonly var group = ref data.Groups[cluster.ChildGroupsStart + g];
            int end = group.ClusterStart + group.ClusterCount;
            for (int c = group.ClusterStart; c < end; c++)
            {
                int page = _page[c];
                if (page < 0 || page == previous) continue;
                previous = page;
                if (cache == null || !cache.TryGet(Archive, page, WorldPageKind.Geometry, out _, priority))
                    ready = false;
            }
        }
        return ready;
    }

    internal ReadOnlySpan<byte> Bytes(int index, WorldPageCache? cache)
    {
        if (cache == null || !cache.TryGet(Archive, _page[index], WorldPageKind.Geometry, out var data))
            throw new InvalidOperationException("A selected cluster was not pinned for its view");
        return data.Span[_offset[index]..];
    }
}