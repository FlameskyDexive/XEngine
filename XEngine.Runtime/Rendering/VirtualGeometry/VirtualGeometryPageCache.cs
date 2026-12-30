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
    private readonly Frontier? _frontier;
    private readonly VirtualGeometrySelector.History _history;
    internal int Capacity => _clusterBySlot.Length;
    internal int VertexCapacity => Capacity * _verticesPerSlot;
    internal int IndexCapacity { get; }
    internal int PendingUploads { get; private set; }

    internal VirtualGeometryPageCache(VirtualGeometryData data, int requestedPages, int stride)
    {
        int pages = Math.Clamp(requestedPages, data.Hierarchy.Roots.Length, data.Clusters.Length);
        int maxIndices = 0, leaves = 0;
        foreach (ref readonly var c in data.Clusters.AsSpan())
        {
            _verticesPerSlot = Math.Max(_verticesPerSlot, c.VertexCount);
            maxIndices = Math.Max(maxIndices, c.IndexCount);
            if (c.ChildGroupsCount == 0) leaves++;
        }
        _history = new VirtualGeometrySelector.History(data.Clusters.Length);
        if (pages < leaves) _frontier = new Frontier(_history);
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
        if (_frontier == null)
            VirtualGeometrySelector.SelectVisible(data, world, scale, viewer, threshold, visible, cache, _history);
        else
            _frontier.Select(data, new VirtualGeometrySelector.SelectionView(world, scale, viewer, threshold),
                Capacity, visible, cache);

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

    // A full-budget draw stays on the linear selector. For an overcommitted
    // mesh, spend each remaining slot on the largest visible error. The
    // queue and finalized entries form a complete cut at all times.
    private sealed class Frontier
    {
        private readonly PriorityQueue<int, (float Key, int Id)> _queue = new();
        private readonly List<(int Id, float Error)> _children = new(4);
        private readonly VirtualGeometrySelector.History _history;

        internal Frontier(VirtualGeometrySelector.History history) => _history = history;

        internal void Select(VirtualGeometryData data, in VirtualGeometrySelector.SelectionView view,
            int capacity, List<int> visible, WorldPageCache? cache)
        {
            visible.Clear();
            _queue.Clear();
            // Separate camera hysteresis from orthographic shadow cascades.
            // A refined region survives a small reversal at the threshold.
            if (!view.Orthographic) _history.Begin();
            var hierarchy = data.Hierarchy;
            foreach (int root in hierarchy.Roots)
            {
                float error = view.Project(hierarchy, root);
                if (error >= 0) Offer(data, root, error, view, visible);
            }
            while (_queue.TryDequeue(out int id, out var priority))
            {
                ref readonly var parent = ref data.Clusters[id];
                int free = capacity - visible.Count - _queue.Count;
                _children.Clear();
                for (int g = 0; g < parent.ChildGroupsCount && _children.Count <= free; g++)
                {
                    ref readonly var group = ref data.Groups[parent.ChildGroupsStart + g];
                    int end = group.ClusterStart + group.ClusterCount;
                    for (int c = group.ClusterStart; c < end; c++)
                    {
                        float error = view.Project(hierarchy, c);
                        if (error < 0) continue;
                        _children.Add((c, error));
                        if (_children.Count > free) break;
                    }
                }

                // Never claim part of a replacement. A blocked group also
                // must not starve a smaller or already resident neighbor.
                if (_children.Count > free || (_children.Count > 0 && data.Stream != null &&
                    !data.Stream.ChildrenReady(data, in parent, cache, (int)MathF.Min(-priority.Key, 1_000_000f))))
                {
                    visible.Add(id);
                    continue;
                }
                if (!view.Orthographic) _history.Refined(id);
                foreach (var child in _children)
                    Offer(data, child.Id, child.Error, view, visible);
            }
        }

        private void Offer(VirtualGeometryData data, int id, float error,
            in VirtualGeometrySelector.SelectionView view, List<int> visible)
        {
            if (!view.Orthographic) error = _history.Score(id, error);
            if (error <= view.Threshold || data.Clusters[id].ChildGroupsCount == 0)
                visible.Add(id);
            else
                _queue.Enqueue(id, (-error, id));
        }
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
