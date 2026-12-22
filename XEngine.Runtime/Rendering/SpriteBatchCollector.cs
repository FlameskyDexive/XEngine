// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.Runtime.Rendering;

/// <summary>One sprite instance in the retained 2D collect list.</summary>
public readonly struct SpriteInstanceRecord
{
    public SpriteInstanceRecord(
        int rendererId,
        int sortingLayer,
        int sortingOrder,
        float distance,
        int materialId,
        int atlasId,
        int sortingGroupId = 0,
        int localSortingLayer = 0,
        int localSortingOrder = 0,
        float localDistance = 0f,
        SpriteMaskInteraction maskInteraction = SpriteMaskInteraction.None)
    {
        RendererId = rendererId;
        SortingLayer = sortingLayer;
        SortingOrder = sortingOrder;
        Distance = distance;
        MaterialId = materialId;
        AtlasId = atlasId;
        SortingGroupId = sortingGroupId;
        LocalSortingLayer = localSortingLayer;
        LocalSortingOrder = localSortingOrder;
        LocalDistance = localDistance;
        MaskInteraction = maskInteraction;
    }

    public int RendererId { get; }
    public int SortingLayer { get; }
    public int SortingOrder { get; }
    public float Distance { get; }
    public int MaterialId { get; }
    public int AtlasId { get; }
    public int SortingGroupId { get; }
    public int LocalSortingLayer { get; }
    public int LocalSortingOrder { get; }
    public float LocalDistance { get; }
    public SpriteMaskInteraction MaskInteraction { get; }
}

/// <summary>A run of sorted instances that share material, atlas, and compatible sort/mask state.</summary>
public readonly struct SpriteBatchRange
{
    public SpriteBatchRange(
        int start,
        int count,
        int materialId,
        int atlasId,
        SpriteMaskInteraction maskInteraction = SpriteMaskInteraction.None)
    {
        Start = start;
        Count = count;
        MaterialId = materialId;
        AtlasId = atlasId;
        MaskInteraction = maskInteraction;
    }

    public int Start { get; }
    public int Count { get; }
    public int MaterialId { get; }
    public int AtlasId { get; }
    public SpriteMaskInteraction MaskInteraction { get; }
}

/// <summary>
/// Sorts sprite instances by layer/order/distance/group/stable id, then merges adjacent runs that share
/// pipeline/material/atlas/mask state so transparent order is preserved.
/// </summary>
public sealed class SpriteBatchCollector
{
    private static readonly SpriteSortComparer Comparer = new();

    private readonly List<SpriteInstanceRecord> _items = new();
    private readonly List<SpriteBatchRange> _batches = new();
    private SpriteInstanceRecord[] _sorted = Array.Empty<SpriteInstanceRecord>();
    private int _count;

    public int InstanceCount => _count;
    public int BatchCount => _batches.Count;
    public SpriteInstanceRecord[] Sorted => _sorted;
    public IReadOnlyList<SpriteBatchRange> Batches => _batches;

    public void Begin()
    {
        _count = 0;
        _batches.Clear();
    }

    public void Add(in SpriteInstanceRecord record)
    {
        if (_count == _items.Count)
            _items.Add(record);
        else
            _items[_count] = record;
        _count++;
    }

    public void SortAndBatch() => SortAndBatch(splitBySortOrder: false);

    /// <summary>
    /// Sorts all submitted sprite instances and merges adjacent compatible runs.
    /// When <paramref name="splitBySortOrder"/> is true (mixed scenes containing non-instanced
    /// renderables such as Spine skeletons, SpriteMasks, SortingGroups, or Sliced sprites),
    /// batches also break whenever sorting layer, sorting order, group, or depth plane changes
    /// so external renderables can interleave cleanly in <see cref="RenderPipeline.SortRenderables"/>.
    /// </summary>
    public void SortAndBatch(bool splitBySortOrder)
    {
        _batches.Clear();
        if (_count == 0)
        {
            _sorted = Array.Empty<SpriteInstanceRecord>();
            return;
        }

        if (_sorted.Length < _count)
            _sorted = new SpriteInstanceRecord[_count];

        for (int i = 0; i < _count; i++)
            _sorted[i] = _items[i];

        Array.Sort(_sorted, 0, _count, Comparer);

        int start = 0;
        SpriteInstanceRecord first = _sorted[0];
        for (int i = 1; i < _count; i++)
        {
            SpriteInstanceRecord current = _sorted[i];
            bool canMerge = current.MaterialId == first.MaterialId
                && current.AtlasId == first.AtlasId
                && current.MaskInteraction == first.MaskInteraction;

            if (canMerge && splitBySortOrder)
            {
                canMerge = current.SortingLayer == first.SortingLayer
                    && current.SortingOrder == first.SortingOrder
                    && current.SortingGroupId == first.SortingGroupId
                    && (current.SortingGroupId == 0 || (current.LocalSortingLayer == first.LocalSortingLayer && current.LocalSortingOrder == first.LocalSortingOrder))
                    && MathF.Abs(current.Distance - first.Distance) <= 1e-5f;
            }

            if (canMerge)
                continue;

            _batches.Add(new SpriteBatchRange(start, i - start, first.MaterialId, first.AtlasId, first.MaskInteraction));
            start = i;
            first = current;
        }

        _batches.Add(new SpriteBatchRange(start, _count - start, first.MaterialId, first.AtlasId, first.MaskInteraction));
    }

    private sealed class SpriteSortComparer : IComparer<SpriteInstanceRecord>
    {
        public int Compare(SpriteInstanceRecord x, SpriteInstanceRecord y)
        {
            int c = x.SortingLayer.CompareTo(y.SortingLayer);
            if (c != 0) return c;
            c = x.SortingOrder.CompareTo(y.SortingOrder);
            if (c != 0) return c;
            // Back-to-front painter's order: farther sprites draw before closer ones.
            c = y.Distance.CompareTo(x.Distance);
            if (c != 0) return c;
            c = x.SortingGroupId.CompareTo(y.SortingGroupId);
            if (c != 0) return c;
            if (x.SortingGroupId != 0)
            {
                c = x.LocalSortingLayer.CompareTo(y.LocalSortingLayer);
                if (c != 0) return c;
                c = x.LocalSortingOrder.CompareTo(y.LocalSortingOrder);
                if (c != 0) return c;
                c = y.LocalDistance.CompareTo(x.LocalDistance);
                if (c != 0) return c;
            }
            return x.RendererId.CompareTo(y.RendererId);
        }
    }
}
