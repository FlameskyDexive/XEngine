// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using XEngine.Runtime.AssetStreaming;

using XEngine.Runtime.VirtualGeometry;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>One submesh's contiguous slice of a selection's packed index staging buffer.</summary>
public struct VgSubMeshRange
{
    public int Start;
    public int Count;
}

/// <summary>
/// Per-view cluster selection: depth-first traversal from the root clusters, descending
/// while a cluster's projected screen-space error exceeds the renderer's pixel-error
/// threshold. Visible cluster indices are packed per submesh into a caller-owned staging
/// array for a single scratch-index-buffer update. Allocation-free on the steady path.
/// </summary>
public static class VirtualGeometrySelector
{
    /// <param name="data">Baked cluster hierarchy.</param>
    /// <param name="world">Renderer local-to-world matrix.</param>
    /// <param name="maxWorldScale">Largest axis scale of <paramref name="world"/>, for bound radii.</param>
    /// <param name="viewer">Rendering view (camera or shadow cascade).</param>
    /// <param name="pixelError">Screen-space error threshold in pixels.</param>
    /// <param name="staging">Caller-owned index staging array, at least data.Indices.Length.</param>
    /// <param name="visibleScratch">Caller-owned scratch list of visible cluster ids.</param>
    /// <param name="ranges">Caller-owned per-submesh output ranges (sized to subMeshCount).</param>
    /// <param name="subMeshCount">Number of submeshes to emit ranges for.</param>
    /// <returns>Total indices written to staging.</returns>
    public static int Select(
        VirtualGeometryData data,
        in Float4x4 world,
        float maxWorldScale,
        in ViewerData viewer,
        float pixelError,
        uint[] staging,
        List<int> visibleScratch,
        VgSubMeshRange[] ranges,
        int subMeshCount)
    {
        SelectVisible(data, world, maxWorldScale, viewer, pixelError, visibleScratch);
        return Pack(data, staging, visibleScratch, ranges, subMeshCount);
    }

    // Streaming and the unrestricted traversal must agree about both
    // visibility and priority. A negative error means fully outside the view.
    internal readonly struct SelectionView
    {
        private readonly Float4x4 _world;
        private readonly Float3 _eye, _forward, _right, _up;
        private readonly float _scale, _pixels, _tx, _ty, _rx, _ry, _corner;
        internal readonly bool Orthographic;
        internal readonly float Threshold;

        internal SelectionView(in Float4x4 world, float scale, in ViewerData viewer, float threshold)
        {
            _world = world;
            _scale = scale;
            _eye = viewer.Position;
            _forward = viewer.Forward;
            _right = viewer.Right;
            _up = viewer.Up;
            Threshold = threshold > 0 ? threshold : 1f;
            Orthographic = viewer.ProjectionMatrix[3, 3] == 1f;
            // Vulkan can reverse Y without changing projected size.
            float py = MathF.Abs(viewer.ProjectionMatrix[1, 1]);
            float px = MathF.Abs(viewer.ProjectionMatrix[0, 0]);
            _pixels = viewer.PixelHeight * .5f * py * scale;
            _ty = py != 0 ? 1f / py : 10f;
            _tx = px != 0 ? 1f / px : tanHalfXFallback(_ty);
            _rx = Orthographic ? 1f : MathF.Sqrt(1f + _tx * _tx);
            _ry = Orthographic ? 1f : MathF.Sqrt(1f + _ty * _ty);
            _corner = MathF.Sqrt(1f + _tx * _tx + _ty * _ty);
        }

        internal float Project(VirtualGeometryHierarchy hierarchy, int id)
        {
            Float4 sphere = hierarchy.Sphere[id];
            Float3 rel = Float4x4.TransformPoint(sphere.XYZ, _world) - _eye;
            float radius = sphere.W * _scale;
            float z = Float3.Dot(rel, _forward);
            float extent = Orthographic ? 1f : z;
            if (z < -radius ||
                MathF.Abs(Float3.Dot(rel, _right)) > extent * _tx + radius * _rx ||
                MathF.Abs(Float3.Dot(rel, _up)) > extent * _ty + radius * _ry)
                return -1f;
            float error = hierarchy.Error[id] * _pixels;
            if (Orthographic || error == 0) return error;
            // The norm of the perspective derivative is |p| / z^2.
            // Bound oblique magnification inside both the sphere and lens.
            // Keep this in sync with both passes of VirtualGeometryCull.
            float depth = MathF.Max(z - radius, .01f);
            float stretch = MathF.Min(_corner, MathF.Max(1f, (Float3.Length(rel) + radius) / depth));
            return error * stretch / depth;
        }
    }

    // Owned by the renderer or its page cache. Only perspective views
    // advance the epoch. Interleaved shadow cascades cannot erase or
    // bias the camera's decisions. No per-frame mark-array clear.
    internal sealed class History(int clusters)
    {
        private readonly uint[] _stamps = new uint[clusters];
        private uint _epoch = 1;

        internal void Begin()
        {
            if (++_epoch != 0) return;
            Array.Clear(_stamps);
            _epoch = 2;
        }

        internal float Score(int id, float error) =>
            _stamps[id] == _epoch - 1 ? error * 1.16f : error;

        internal void Refined(int id) => _stamps[id] = _epoch;
    }

    internal static void SelectVisible(VirtualGeometryData data, in Float4x4 world, float maxWorldScale,
        in ViewerData viewer, float pixelError, List<int> visibleScratch, WorldPageCache? cache = null,
        History? history = null)
    {
        visibleScratch.Clear();
        var clusters = data.Clusters;

        var view = new SelectionView(world, maxWorldScale, viewer, pixelError);
        if (view.Orthographic) history = null;
        history?.Begin();
        var hierarchy = data.Hierarchy;
        _stack.Clear();
        _stack.AddRange(hierarchy.Roots);

        while (_stack.Count > 0)
        {
            int clusterIndex = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            ref readonly var cluster = ref clusters[clusterIndex];

            float sse = view.Project(hierarchy, clusterIndex);
            if (sse < 0) continue;
            if (history != null) sse = history.Score(clusterIndex, sse);
            // Retain the parent until the entire replacement group can be drawn.
            // This also gives callers without a page cache a valid, resident cut.
            if (sse <= view.Threshold || cluster.ChildGroupsCount == 0 ||
                (data.Stream != null && !data.Stream.ChildrenReady(data, in cluster, cache,
                    (int)Math.Min(sse, 1_000_000f))))
            {
                visibleScratch.Add(clusterIndex);
                continue;
            }

            history?.Refined(clusterIndex);
            // Too coarse — descend into this cluster's child group(s).
            for (int g = 0; g < cluster.ChildGroupsCount; g++)
            {
                ref readonly var group = ref data.Groups[cluster.ChildGroupsStart + g];
                for (int c = group.ClusterStart; c < group.ClusterStart + group.ClusterCount; c++)
                    _stack.Add(c);
            }
        }

    }

    // Pack indices per submesh so each material draws one contiguous range. Paged buffers
    // map a cluster's baked vertex slice onto a physical GPU page before encoding the draw.
    internal static int Pack(VirtualGeometryData data, uint[] staging, List<int> visibleScratch,
        VgSubMeshRange[] ranges, int subMeshCount, int[]? slotByCluster = null, int pageVertices = 0,
        WorldPageCache? cache = null)
    {
        var clusters = data.Clusters;
        uint[] indices = data.Indices;
        int used = 0;
        for (int s = 0; s < subMeshCount; s++)
            ranges[s] = default;

        for (int s = 0; s < subMeshCount; s++)
        {
            int start = used;
            for (int v = 0; v < visibleScratch.Count; v++)
            {
                ref readonly var cluster = ref clusters[visibleScratch[v]];
                if (cluster.SubMesh != s) continue;
                if (slotByCluster == null)
                    Array.Copy(indices, cluster.IndexStart, staging, used, cluster.IndexCount);
                else if (data.Stream is { } stream && stream.IsPaged(visibleScratch[v]))
                {
                    int id = visibleScratch[v];
                    var block = stream.Bytes(id, cache);
                    var local = MemoryMarshal.Cast<byte, ushort>(block.Slice(
                        cluster.VertexCount * stream.Stride, cluster.IndexCount * sizeof(ushort)));
                    int offset = slotByCluster[id] * pageVertices;
                    for (int j = 0; j < local.Length; j++)
                        staging[used + j] = (uint)(local[j] + offset);
                }
                else
                {
                    int offset = slotByCluster[visibleScratch[v]] * pageVertices - cluster.VertexStart;
                    for (int j = 0; j < cluster.IndexCount; j++)
                        staging[used + j] = (uint)((int)indices[cluster.IndexStart + j] + offset);
                }
                used += cluster.IndexCount;
            }
            ranges[s] = new VgSubMeshRange { Start = start, Count = used - start };
        }

        return used;
    }

    private static float tanHalfXFallback(float tanHalfY) => tanHalfY * 1.7777f;

    // Traversal stack, reused across calls (selection is never re-entrant: main-thread only).
    private static readonly List<int> _stack = new(256);
}
