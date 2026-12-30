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

    internal static void SelectVisible(VirtualGeometryData data, in Float4x4 world, float maxWorldScale,
        in ViewerData viewer, float pixelError, List<int> visibleScratch, WorldPageCache? cache = null)
    {
        visibleScratch.Clear();
        var clusters = data.Clusters;

        // Screen-space error factor: pixels of deviation per unit error at unit distance.
        // Flipping Y for Vulkan must not flip a frustum extent or a pixel error.
        bool ortho = viewer.ProjectionMatrix[3, 3] == 1f;
        float proj11 = Math.Abs(viewer.ProjectionMatrix[1, 1]);
        float proj00 = Math.Abs(viewer.ProjectionMatrix[0, 0]);
        float sseFactor = viewer.PixelHeight * 0.5f * proj11 * maxWorldScale;
        float threshold = pixelError > 0f ? pixelError : 1f;

        // View basis culling in world space (ViewerData carries the camera axes).
        Float3 camPos = viewer.Position;
        Float3 camFwd = viewer.Forward;
        Float3 camRight = viewer.Right;
        Float3 camUp = viewer.Up;
        float tanHalfY = proj11 != 0f ? 1f / proj11 : 10f;
        float tanHalfX = proj00 != 0f ? 1f / proj00 : tanHalfXFallback(tanHalfY);
        float radiusFactorX = ortho ? 1f : MathF.Sqrt(1f + tanHalfX * tanHalfX);
        float radiusFactorY = ortho ? 1f : MathF.Sqrt(1f + tanHalfY * tanHalfY);

        var hierarchy = data.Hierarchy;
        _stack.Clear();
        _stack.AddRange(hierarchy.Roots);

        while (_stack.Count > 0)
        {
            int clusterIndex = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            ref readonly var cluster = ref clusters[clusterIndex];

            Float4 sphere = hierarchy.Sphere[clusterIndex];
            Float3 center = Float4x4.TransformPoint(sphere.XYZ, world);
            float radius = sphere.W * maxWorldScale;

            // Frustum test in view basis coordinates: reject clusters fully outside any side.
            Float3 rel = center - camPos;
            float z = Float3.Dot(rel, camFwd);
            float x = Float3.Dot(rel, camRight);
            float y = Float3.Dot(rel, camUp);
            float zt = (ortho ? 1f : z) * tanHalfX + radius * radiusFactorX;
            float yt = (ortho ? 1f : z) * tanHalfY + radius * radiusFactorY;
            if (z < -radius || x < -zt || x > zt || y < -yt || y > yt)
                continue;

            float sse = hierarchy.Error[clusterIndex] * sseFactor / (ortho ? 1f : Math.Max(z - radius, 0.01f));
            // Retain the parent until the entire replacement group can be drawn.
            // This also gives callers without a page cache a valid, resident cut.
            if (sse <= threshold || cluster.ChildGroupsCount == 0 ||
                (data.Stream != null && !data.Stream.ChildrenReady(data, in cluster, cache,
                    (int)Math.Min(sse, 1_000_000f))))
            {
                visibleScratch.Add(clusterIndex);
                continue;
            }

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
