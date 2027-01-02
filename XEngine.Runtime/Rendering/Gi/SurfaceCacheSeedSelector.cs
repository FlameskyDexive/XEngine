// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Bounded, stable sampling of the neighborhood. A change at the edge of the cache
/// should not renumber the samples on every other building. Use a priority derived
/// from the instance id and its angular extent, independent of TLAS traversal order.
/// </summary>
internal sealed class SurfaceCacheSeedSelector
{
    // The browser selectively AOT-compiles the selector but runs generic
    // priority-queue methods in the interpreter. Keep the small four-way heap
    // here so that each candidate stays on the compiled side of the boundary.
    private readonly record struct Candidate(int Index, float Score);
    private Candidate[] _heap = [];
    private int _count;
    private int[] _selected = [];

    internal ReadOnlySpan<int> Select(SurfaceCacheRayScene scene, Float3 eye, float radius, int capacity)
    {
        if (capacity < 1 || scene.TlasNodes.Length == 0) return [];
        _count = 0;
        if (_heap.Length < capacity) _heap = new Candidate[capacity];
        PrepareBounds(scene);
        if (_selected.Length < capacity) _selected = new int[capacity];
        float rangeSq = MathF.Max(0.001f, radius * radius);
        // Just above the rooftops, a single tall structure can intersect the
        // neighborhood and leave every street without a sample. Expand the
        // search a bounded number of times, keeping the same per-frame budget.
        int target = Math.Min(scene.TlasInstances.Length, Math.Max(1, capacity / 4));
        for (int pass = 0; ; pass++)
        {
            _cutoff = 0;
            Visit(scene, 0, eye, rangeSq, capacity);
            if (_count >= target || pass >= 2) break;
            _count = 0;
            rangeSq *= 4f;
        }
        if (_count == 0)
            Visit(scene, 0, eye, float.PositiveInfinity, capacity);
        int count = _count;
        while (_count > 0)
        {
            _selected[--_count] = _heap[0].Index;
            if (_count != 0) ReplaceMin(_heap[_count]);
        }
        return _selected.AsSpan(0, count);
    }

    // The TLAS nodes are in preorder and are replaced on a spatial rebuild.
    // Cache a score upper bound for each subtree without growing BLAS nodes.
    // A moving camera only needs distances for candidates that can still win.
    private SurfaceCacheRayScene.BvhNode[] _nodes = [];
    private float[] _maxWeight = [], _weight = [];
    private float _cutoff;

    private void PrepareBounds(SurfaceCacheRayScene scene)
    {
        var nodes = scene.TlasNodes;
        if (ReferenceEquals(nodes, _nodes)) return;
        var instances = scene.TlasInstances;
        if (_maxWeight.Length < nodes.Length) _maxWeight = new float[nodes.Length];
        if (_weight.Length < instances.Length) _weight = new float[instances.Length];
        for (int k = nodes.Length - 1; k >= 0; k--)
        {
            ref readonly var node = ref nodes[k];
            if (!node.IsLeaf)
            {
                _maxWeight[k] = MathF.Max(_maxWeight[node.Left], _maxWeight[node.Right]);
                continue;
            }

            float best = 0;
            int end = node.First + node.Count;
            for (int i = node.First; i < end; i++)
            {
                var instance = instances[i];
                float w = Weight(instance.Id, Float3.DistanceSquared(instance.WorldMin, instance.WorldMax));
                _weight[i] = w;
                best = MathF.Max(best, w);
            }
            _maxWeight[k] = best;
        }
        _nodes = nodes;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private void Visit(SurfaceCacheRayScene scene, int nodeIndex, Float3 eye, float rangeSq, int capacity)
    {
        ref readonly var node = ref _nodes[nodeIndex];
        float maxWeight = _maxWeight[nodeIndex];
        if (maxWeight < _cutoff) return;
        float nodeDist = BoundsDistanceSq(eye, node.Min, node.Max);
        if (nodeDist > rangeSq || Score(maxWeight, nodeDist, rangeSq) < _cutoff) return;
        if (!node.IsLeaf)
        {
            Visit(scene, node.Left, eye, rangeSq, capacity);
            Visit(scene, node.Right, eye, rangeSq, capacity);
            return;
        }
        int end = node.First + node.Count;
        for (int index = node.First; index < end; index++)
        {
            float w = _weight[index];
            if (w < _cutoff) continue;
            var instance = scene.TlasInstances[index];
            float d2 = BoundsDistanceSq(eye, instance.WorldMin, instance.WorldMax);
            if (d2 > rangeSq) continue;
            float score = Score(w, d2, rangeSq);
            if (score < _cutoff) continue;
            if (_count < capacity)
            {
                int at = _count++;
                while (at != 0)
                {
                    int parent = (at - 1) >> 2;
                    if (score >= _heap[parent].Score) break;
                    _heap[at] = _heap[parent];
                    at = parent;
                }
                _heap[at] = new Candidate(index, score);
                if (_count < capacity) continue;
            }
            else if (score > _cutoff)
                ReplaceMin(new Candidate(index, score));
            _cutoff = _heap[0].Score;
        }
    }

    private void ReplaceMin(Candidate incoming)
    {
        int at = 0;
        while (true)
        {
            int child = at * 4 + 1;
            if (child >= _count) break;
            int end = Math.Min(child + 4, _count);
            for (int j = child + 1; j < end; j++)
                if (_heap[j].Score < _heap[child].Score) child = j;
            if (_heap[child].Score >= incoming.Score) break;
            _heap[at] = _heap[child];
            at = child;
        }
        _heap[at] = incoming;
    }

    internal static float Priority(int instanceId, float distanceSq, float rangeSq, float extentSq)
        => Score(Weight(instanceId, extentSq), distanceSq, rangeSq);

    private static float Score(float weight, float distanceSq, float rangeSq)
        => weight / (1f + 12f * (distanceSq / rangeSq));

    private static float Weight(int instanceId, float extentSq)
    {
        uint bits = unchecked((uint)instanceId * 2654435761u);
        bits = unchecked((bits ^ (bits >> 16)) * 2246822519u);
        float sample = ((bits >> 8) + 1f) * (1f / 16777216f);
        return Math.Clamp(extentSq, 0.5f, 36f) / sample;
    }

    private static float BoundsDistanceSq(Float3 p, Float3 min, Float3 max)
    {
        float dx = MathF.Max(MathF.Max(min.X - p.X, p.X - max.X), 0f);
        float dy = MathF.Max(MathF.Max(min.Y - p.Y, p.Y - max.Y), 0f);
        float dz = MathF.Max(MathF.Max(min.Z - p.Z, p.Z - max.Z), 0f);
        return dx * dx + dy * dy + dz * dz;
    }
}
