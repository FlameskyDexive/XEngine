// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.VirtualGeometry;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// CPU-to-GPU geometry streaming for memory-limited renderers. One page holds one
/// cluster. Topology remains available on the CPU. Detail may come from the asset
/// or an asynchronous page cache. Physical slots are reused across draws and frames.
/// </summary>
internal sealed class VirtualGeometryPageCache
{
    private readonly int[] _slotByCluster;
    private readonly int[] _clusterBySlot;
    private readonly bool[] _pinned;
    private readonly int[] _pendingSlots;
    private readonly byte[] _upload;
    private readonly int _verticesPerSlot;
    private int _cursor;
    internal int Capacity => _clusterBySlot.Length;
    internal int VertexCapacity => Capacity * _verticesPerSlot;
    internal int IndexCapacity { get; }
    internal int PendingUploads { get; private set; }

    internal VirtualGeometryPageCache(VirtualGeometryData data, int requestedPages, int stride)
    {
        int pages = Math.Clamp(requestedPages, data.Hierarchy.Roots.Length, data.Clusters.Length);
        int maxIndices = 0;
        foreach (ref readonly var c in data.Clusters.AsSpan())
        {
            _verticesPerSlot = Math.Max(_verticesPerSlot, c.VertexCount);
            maxIndices = Math.Max(maxIndices, c.IndexCount);
        }
        IndexCapacity = checked(maxIndices * pages);
        _upload = new byte[checked(_verticesPerSlot * stride)];
        _slotByCluster = new int[data.Clusters.Length];
        _clusterBySlot = new int[pages];
        _pinned = new bool[pages];
        _pendingSlots = new int[pages];
        Array.Fill(_slotByCluster, -1);
        Array.Fill(_clusterBySlot, -1);
    }

    internal int Select(VirtualGeometryData data, in Float4x4 world, float scale, in ViewerData viewer,
        float threshold, uint[] staging, List<int> visible, VgSubMeshRange[] ranges,
        WorldPageCache? cache = null)
    {
        // Relax the pixel error as a unit. Dropping arbitrary visible clusters to fit the
        // physical pages would leave holes. Root capacity guarantees the last cut fits.
        for (int attempt = 0; ; attempt++)
        {
            VirtualGeometrySelector.SelectVisible(data, world, scale, viewer, threshold, visible, cache);
            if (visible.Count <= Capacity) break;
            threshold = attempt >= 10 ? float.PositiveInfinity : Math.Max(0.25f, threshold) * 2f;
        }
        // Pin hits before allocating misses so a miss never replaces another visible page.
        Array.Clear(_pinned);
        for (int i = 0; i < visible.Count; i++)
        {
            int slot = _slotByCluster[visible[i]];
            if (slot >= 0) _pinned[slot] = true;
        }
        PendingUploads = 0;
        for (int i = 0; i < visible.Count; i++)
        {
            int cluster = visible[i];
            if (_slotByCluster[cluster] >= 0) continue;
            while (_pinned[_cursor]) _cursor = (_cursor + 1) % Capacity;
            int slot = _cursor;
            _cursor = (_cursor + 1) % Capacity;
            int old = _clusterBySlot[slot];
            if (old >= 0) _slotByCluster[old] = -1;
            _clusterBySlot[slot] = cluster;
            _slotByCluster[cluster] = slot;
            _pendingSlots[PendingUploads++] = slot;
            _pinned[slot] = true;
        }
        return VirtualGeometrySelector.Pack(data, staging, visible, ranges,
            Math.Max(1, data.SubMeshCount), _slotByCluster, _verticesPerSlot, cache);
    }

    internal void Upload(CommandBuffer cmd, VirtualGeometryData data, VirtualGeometryGpuResources resources,
        WorldPageCache? cache = null)
    {
        if (PendingUploads == 0) return;
        int bytes = 0;
        for (int i = 0; i < PendingUploads; i++)
        {
            int slot = _pendingSlots[i];
            ref readonly var c = ref data.Clusters[_clusterBySlot[slot]];
            int size = c.VertexCount * resources.Layout.Size;
            uint offset = (uint)(slot * _upload.Length);
            if (data.Stream is { } stream && stream.IsPaged(_clusterBySlot[slot]))
            {
                var block = stream.Bytes(_clusterBySlot[slot], cache);
                cmd.UpdateBuffer<byte>(resources.VertexBuffer, block[..size], offset);
            }
            else
            {
                VirtualGeometrySystem.WriteVertexRange(data, resources, _upload, c.VertexStart, c.VertexCount);
                cmd.UpdateBuffer<byte>(resources.VertexBuffer, _upload.AsSpan(0, size), offset);
            }
            bytes += size;
        }
        RenderStats.RecordVirtualGeometryPages(PendingUploads, bytes);
        PendingUploads = 0;
    }
}
