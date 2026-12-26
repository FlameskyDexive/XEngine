// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Surface Area Heuristic (8-bin SAH) BVH builder and fast bottom-up refitter used by
/// <see cref="ComputeRayTracingAccelStruct"/> for both triangle BLAS and world-space TLAS trees.
/// </summary>
internal static class SahBvhBuilder
{
    private const int NumBins = 8;
    private const float TraversalCost = 1.0f;
    private const float IntersectCost = 1.25f;

    internal struct Node
    {
        public Float3 Min;
        public Float3 Max;
        public int Left;
        public int Right;
        public int First;
        public int Count;
        public readonly bool IsLeaf => Count != 0;
    }

    internal readonly struct BuildResult
    {
        public readonly Node[] Nodes;
        public readonly int[] Order;
        public readonly Float3 RootMin;
        public readonly Float3 RootMax;

        public BuildResult(Node[] nodes, int[] order, Float3 rootMin, Float3 rootMax)
        {
            Nodes = nodes;
            Order = order;
            RootMin = rootMin;
            RootMax = rootMax;
        }
    }

    private struct Bin
    {
        public Float3 Min;
        public Float3 Max;
        public int Count;
    }

    internal static BuildResult BuildTriangles(Float3[] positions, uint[] indices, int maxLeafSize = 4)
    {
        int triCount = indices.Length / 3;
        if (triCount == 0)
            return new BuildResult(Array.Empty<Node>(), Array.Empty<int>(), Float3.Zero, Float3.Zero);

        var primMin = new Float3[triCount];
        var primMax = new Float3[triCount];
        var primCentroid = new Float3[triCount];
        for (int t = 0; t < triCount; t++)
        {
            Float3 a = positions[(int)indices[t * 3]];
            Float3 b = positions[(int)indices[t * 3 + 1]];
            Float3 c = positions[(int)indices[t * 3 + 2]];
            Float3 lo = Min3(a, Min3(b, c));
            Float3 hi = Max3(a, Max3(b, c));
            primMin[t] = lo;
            primMax[t] = hi;
            primCentroid[t] = (lo + hi) * 0.5f;
        }

        return BuildFromBounds(primMin, primMax, primCentroid, maxLeafSize);
    }

    internal static BuildResult BuildAabbs(ReadOnlySpan<Float3> mins, ReadOnlySpan<Float3> maxs, int maxLeafSize = 1)
    {
        int count = mins.Length;
        if (count == 0)
            return new BuildResult(Array.Empty<Node>(), Array.Empty<int>(), Float3.Zero, Float3.Zero);

        var primMin = new Float3[count];
        var primMax = new Float3[count];
        var primCentroid = new Float3[count];
        for (int i = 0; i < count; i++)
        {
            primMin[i] = mins[i];
            primMax[i] = maxs[i];
            primCentroid[i] = (mins[i] + maxs[i]) * 0.5f;
        }

        return BuildFromBounds(primMin, primMax, primCentroid, maxLeafSize);
    }

    /// <summary>
    /// Refits an existing triangle BLAS tree bottom-up in O(N) without changing node topology.
    /// Ideal for skinned or morphed dynamic geometry.
    /// </summary>
    internal static void RefitTriangles(Node[] nodes, int[] order, Float3[] positions, uint[] indices)
    {
        // Nodes are built pre-order (parent index < child index), so reverse iteration visits children before parents.
        for (int i = nodes.Length - 1; i >= 0; i--)
        {
            ref Node node = ref nodes[i];
            if (node.IsLeaf)
            {
                Float3 lo = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                Float3 hi = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                int end = node.First + node.Count;
                for (int k = node.First; k < end; k++)
                {
                    int tri = order[k] * 3;
                    Float3 a = positions[(int)indices[tri]];
                    Float3 b = positions[(int)indices[tri + 1]];
                    Float3 c = positions[(int)indices[tri + 2]];
                    lo = Min3(lo, Min3(a, Min3(b, c)));
                    hi = Max3(hi, Max3(a, Max3(b, c)));
                }
                node.Min = lo;
                node.Max = hi;
            }
            else
            {
                node.Min = Min3(nodes[node.Left].Min, nodes[node.Right].Min);
                node.Max = Max3(nodes[node.Left].Max, nodes[node.Right].Max);
            }
        }
    }

    internal static GpuRtBvhNode ToGpuNode(in Node node, int[]? singleLeafRemapOrder = null)
    {
        int leftOrFirst;
        int rightOrCount;
        if (node.IsLeaf)
        {
            int first = singleLeafRemapOrder != null ? singleLeafRemapOrder[node.First] : node.First;
            leftOrFirst = -(first + 1);
            rightOrCount = node.Count;
        }
        else
        {
            leftOrFirst = node.Left;
            rightOrCount = node.Right;
        }
        return new GpuRtBvhNode
        {
            MinLeft = new Float4(node.Min.X, node.Min.Y, node.Min.Z, BitConverter.Int32BitsToSingle(leftOrFirst)),
            MaxRight = new Float4(node.Max.X, node.Max.Y, node.Max.Z, BitConverter.Int32BitsToSingle(rightOrCount)),
        };
    }

    private static BuildResult BuildFromBounds(Float3[] primMin, Float3[] primMax, Float3[] primCentroid, int maxLeafSize)
    {
        int count = primMin.Length;
        int clampedLeaf = Math.Max(1, maxLeafSize);
        var order = new int[count];
        for (int i = 0; i < count; i++)
            order[i] = i;

        var nodes = new Node[Math.Max(1, count * 2 - 1)];
        int nodeCount = 0;

        BuildRecursive(nodes, ref nodeCount, order, primMin, primMax, primCentroid, 0, count, clampedLeaf, depth: 0);

        if (nodeCount < nodes.Length)
            Array.Resize(ref nodes, nodeCount);

        return new BuildResult(nodes, order, nodes[0].Min, nodes[0].Max);
    }

    private static int BuildRecursive(
        Node[] nodes,
        ref int nodeCount,
        int[] order,
        Float3[] primMin,
        Float3[] primMax,
        Float3[] primCentroid,
        int start,
        int count,
        int maxLeafSize,
        int depth)
    {
        int nodeIdx = nodeCount++;
        Float3 bMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        Float3 bMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        Float3 cMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        Float3 cMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

        int end = start + count;
        for (int i = start; i < end; i++)
        {
            int idx = order[i];
            bMin = Min3(bMin, primMin[idx]);
            bMax = Max3(bMax, primMax[idx]);
            cMin = Min3(cMin, primCentroid[idx]);
            cMax = Max3(cMax, primCentroid[idx]);
        }

        // Guard against stack depth overflow (GPU traversal stack is 32 deep).
        // Single-instance TLAS leaves (maxLeafSize == 1) always split down to count == 1.
        if (count <= maxLeafSize || (maxLeafSize > 1 && depth >= 28))
        {
            nodes[nodeIdx] = new Node { Min = bMin, Max = bMax, First = start, Count = count };
            return nodeIdx;
        }

        float parentArea = SurfaceArea(bMin, bMax);
        Float3 cExtent = cMax - cMin;

        int bestAxis = -1;
        float bestSplitPos = 0f;
        float bestCost = maxLeafSize == 1 ? float.PositiveInfinity : count * IntersectCost;

        Span<Bin> bins = stackalloc Bin[NumBins];
        Span<Float3> leftMin = stackalloc Float3[NumBins - 1];
        Span<Float3> leftMax = stackalloc Float3[NumBins - 1];
        Span<int> leftCount = stackalloc int[NumBins - 1];

        for (int axis = 0; axis < 3; axis++)
        {
            float extent = GetAxis(cExtent, axis);
            if (extent <= 1e-6f)
                continue;

            float axisMin = GetAxis(cMin, axis);
            float scale = NumBins / extent;

            for (int b = 0; b < NumBins; b++)
            {
                bins[b] = new Bin
                {
                    Min = new Float3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity),
                    Max = new Float3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity),
                    Count = 0,
                };
            }

            for (int i = start; i < end; i++)
            {
                int idx = order[i];
                int binIdx = Math.Clamp((int)((GetAxis(primCentroid[idx], axis) - axisMin) * scale), 0, NumBins - 1);
                bins[binIdx].Count++;
                bins[binIdx].Min = Min3(bins[binIdx].Min, primMin[idx]);
                bins[binIdx].Max = Max3(bins[binIdx].Max, primMax[idx]);
            }

            // Left-to-right sweep.
            Float3 accMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Float3 accMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            int accCount = 0;
            for (int s = 0; s < NumBins - 1; s++)
            {
                if (bins[s].Count > 0)
                {
                    accMin = Min3(accMin, bins[s].Min);
                    accMax = Max3(accMax, bins[s].Max);
                    accCount += bins[s].Count;
                }
                leftMin[s] = accMin;
                leftMax[s] = accMax;
                leftCount[s] = accCount;
            }

            // Right-to-left sweep + SAH cost evaluation.
            accMin = new Float3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            accMax = new Float3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            accCount = 0;
            float invParentArea = parentArea > 1e-12f ? 1.0f / parentArea : 0.0f;
            for (int s = NumBins - 2; s >= 0; s--)
            {
                if (bins[s + 1].Count > 0)
                {
                    accMin = Min3(accMin, bins[s + 1].Min);
                    accMax = Max3(accMax, bins[s + 1].Max);
                    accCount += bins[s + 1].Count;
                }
                if (leftCount[s] == 0 || accCount == 0)
                    continue;

                float cost = TraversalCost + IntersectCost * invParentArea *
                    (leftCount[s] * SurfaceArea(leftMin[s], leftMax[s]) + accCount * SurfaceArea(accMin, accMax));
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestAxis = axis;
                    bestSplitPos = axisMin + (s + 1) * (extent / NumBins);
                }
            }
        }

        int mid;
        if (bestAxis >= 0)
        {
            mid = Partition(order, primCentroid, start, end, bestAxis, bestSplitPos);
            if (mid <= start || mid >= end)
                mid = start + (count >> 1);
        }
        else if (maxLeafSize == 1)
        {
            // Force split for single-instance TLAS leaves even if centroids coincide.
            mid = start + (count >> 1);
        }
        else
        {
            nodes[nodeIdx] = new Node { Min = bMin, Max = bMax, First = start, Count = count };
            return nodeIdx;
        }

        int leftChild = BuildRecursive(nodes, ref nodeCount, order, primMin, primMax, primCentroid,
            start, mid - start, maxLeafSize, depth + 1);
        int rightChild = BuildRecursive(nodes, ref nodeCount, order, primMin, primMax, primCentroid,
            mid, end - mid, maxLeafSize, depth + 1);

        nodes[nodeIdx] = new Node
        {
            Min = bMin,
            Max = bMax,
            Left = leftChild,
            Right = rightChild,
            First = 0,
            Count = 0,
        };
        return nodeIdx;
    }

    private static int Partition(int[] order, Float3[] centroids, int start, int end, int axis, float splitPos)
    {
        int i = start;
        int j = end - 1;
        while (i <= j)
        {
            if (GetAxis(centroids[order[i]], axis) < splitPos)
            {
                i++;
            }
            else
            {
                (order[i], order[j]) = (order[j], order[i]);
                j--;
            }
        }
        return i;
    }

    private static float GetAxis(Float3 v, int axis) => axis switch
    {
        0 => v.X,
        1 => v.Y,
        _ => v.Z,
    };

    private static Float3 Min3(Float3 a, Float3 b) => new(
        a.X < b.X ? a.X : b.X,
        a.Y < b.Y ? a.Y : b.Y,
        a.Z < b.Z ? a.Z : b.Z);

    private static Float3 Max3(Float3 a, Float3 b) => new(
        a.X > b.X ? a.X : b.X,
        a.Y > b.Y ? a.Y : b.Y,
        a.Z > b.Z ? a.Z : b.Z);

    private static float SurfaceArea(Float3 min, Float3 max)
    {
        Float3 d = Max3(max - min, Float3.Zero);
        return 2.0f * (d.X * d.Y + d.Y * d.Z + d.Z * d.X);
    }
}
